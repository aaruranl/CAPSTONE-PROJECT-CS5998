"""
Demo app traffic: plays the shop's customers, so that the demo app writes live logs.

    python scripts/14_demo_traffic.py                             # about 2 requests per second, until Ctrl+C
    python scripts/14_demo_traffic.py --rate 5 --minutes 10       # 5 per second for 10 minutes
    python scripts/14_demo_traffic.py --rate 0 --requests 4000    # as fast as possible: a normal run to learn from
    python scripts/14_demo_traffic.py --url https://<your-app>.azurewebsites.net --api-key <key>
    python scripts/14_demo_traffic.py --fault bank-down --fault-minutes 2 --minutes 3   # a 2-minute incident

What the customers do (the shares are chosen to look like a small shop; they are not measured):
    48%  place an order: 1-5 different products, 1-4 of each (a few for an unknown customer)
    15%  look at an order (some no longer exist)          10%  cancel an order
     8%  list their orders                                  7%  look at a product (a few unknown)
     5%  list the products                                  5%  restock a product (the shop owner)
     2%  send an order without items (a broken client)
Everything here is NORMAL use: refused requests (unknown order, out of stock, declined card)
happen in every real shop, so warnings are part of normal. A fault happens only when --fault
switches one on in the app (its fault switch, POST /faults/{name}; docs/13_fault_switch.md):
bank-down, bank-error or skip-payment, for --fault-minutes, hitting --fault-rate of the requests.

The requests come at random moments (a Poisson process, like real customers) with the
given average rate. The random choices use a fixed seed (--seed); the exact order still varies a
little from run to run, because the requests run at the same time.
"""
import argparse
import os
import random
import threading
import time
from collections import Counter
from concurrent.futures import ThreadPoolExecutor

import httpx

ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
ap.add_argument("--url", default="http://127.0.0.1:5080", help="the demo app")
ap.add_argument("--api-key", default=os.environ.get("DEMO_API_KEY"), help="the app's ApiKey, if it has one "
                "(or set DEMO_API_KEY)")
ap.add_argument("--rate", type=float, default=2.0, help="requests per second on average; 0 = as fast as possible")
ap.add_argument("--minutes", type=float, help="stop after this many minutes")
ap.add_argument("--requests", type=int, help="stop after this many requests")
ap.add_argument("--workers", type=int, default=12, help="requests that may run at the same time")
ap.add_argument("--seed", type=int, default=42)
ap.add_argument("--fault", choices=["bank-down", "bank-error", "skip-payment"],
                help="switch this fault on in the app before sending (it switches itself off later)")
ap.add_argument("--fault-rate", type=float, default=1.0, help="share of the requests the fault hits (default 1)")
ap.add_argument("--fault-minutes", type=int, default=5, help="how long the fault stays on (default 5)")
args = ap.parse_args()

CUSTOMERS, PRODUCTS = 50, 20  # what the app's database is seeded with
rng = random.Random(args.seed)  # used by the main thread only
order_lock = threading.Lock()
highest_order = 0               # the newest order ID seen, so that looks and cancels hit real orders
counts: Counter = Counter()
counts_lock = threading.Lock()


def next_request() -> tuple[str, str, dict | None]:
    """(method, path, JSON body) of the next customer action."""
    r = rng.random()
    with order_lock:
        some_order = rng.randint(1, max(highest_order, 50) + 10)
    if r < 0.48:
        customer = 999 if rng.random() < 0.01 else rng.randint(1, CUSTOMERS)
        products = rng.sample(range(1, PRODUCTS + 1), rng.choices([1, 2, 3, 4, 5], [40, 30, 15, 10, 5])[0])
        return "POST", "/orders", {"customerId": customer,
                                   "items": [{"productId": p, "quantity": rng.randint(1, 4)} for p in products]}
    if r < 0.63:
        return "GET", f"/orders/{some_order}", None
    if r < 0.73:
        return "POST", f"/orders/{some_order}/cancel", None
    if r < 0.81:
        return "GET", f"/customers/{rng.randint(1, CUSTOMERS)}/orders", None
    if r < 0.88:
        return "GET", f"/products/{rng.randint(1, PRODUCTS + 1)}", None
    if r < 0.93:
        return "GET", "/products", None
    if r < 0.98:
        return "POST", f"/products/{rng.randint(1, PRODUCTS)}/restock", {"quantity": rng.randint(20, 60)}
    return "POST", "/orders", {"customerId": rng.randint(1, CUSTOMERS), "items": []}


def send(client: httpx.Client, method: str, path: str, body: dict | None) -> None:
    global highest_order
    try:
        response = client.request(method, path, json=body)
        outcome = response.status_code
        if method == "POST" and path == "/orders" and outcome == 201:
            with order_lock:
                highest_order = max(highest_order, response.json()["id"])
    except httpx.HTTPError as e:
        outcome = e.__class__.__name__
    with counts_lock:
        counts[outcome] += 1


def report(started: float) -> None:
    with counts_lock:
        done = sum(counts.values())
        detail = ", ".join(f"{k}: {v}" for k, v in sorted(counts.items(), key=str))
    print(f"{time.time() - started:6.0f} s  {done:,} requests ({done / max(time.time() - started, 1e-9):.1f}/s)  {detail}",
          flush=True)


def main() -> None:
    headers = {"X-Api-Key": args.api_key} if args.api_key else {}
    deadline = time.time() + args.minutes * 60 if args.minutes else None
    started = last_report = time.time()
    sent = 0
    print(f"Sending to {args.url} ({'as fast as possible' if args.rate <= 0 else f'{args.rate}/s on average'}); "
          "Ctrl+C to stop", flush=True)
    with httpx.Client(base_url=args.url, headers=headers, timeout=30) as client, \
            ThreadPoolExecutor(args.workers) as pool:
        waiting = threading.BoundedSemaphore(args.workers * 4)  # never pile up more than this
        if args.fault:
            client.post(f"/faults/{args.fault}", params={"rate": args.fault_rate, "minutes": args.fault_minutes}) \
                  .raise_for_status()
            print(f"Fault {args.fault} switched on for {args.fault_minutes} min, "
                  f"{args.fault_rate:.0%} of the requests", flush=True)

        def run(request):
            try:
                send(client, *request)
            finally:
                waiting.release()

        try:
            while (args.requests is None or sent < args.requests) and (deadline is None or time.time() < deadline):
                if args.rate > 0:
                    time.sleep(rng.expovariate(args.rate))  # random gaps, like real customers
                waiting.acquire()
                pool.submit(run, next_request())
                sent += 1
                if time.time() - last_report >= 10:
                    report(started)
                    last_report = time.time()
        except KeyboardInterrupt:
            print("stopping...", flush=True)
    report(started)


if __name__ == "__main__":
    main()
