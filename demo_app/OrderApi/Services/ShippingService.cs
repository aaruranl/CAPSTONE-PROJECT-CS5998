using Microsoft.EntityFrameworkCore;
using OrderApi.Data;

namespace OrderApi.Services;

public class ShippingService(AppDb db, ILogger<ShippingService> log)
{
    public async Task ScheduleAsync(int orderId)
    {
        var shipment = new Shipment { OrderId = orderId };
        db.Shipments.Add(shipment);
        await db.SaveChangesAsync();
        log.LogInformation("Scheduled shipment {ShipmentId} for order {OrderId}", shipment.Id, orderId);
    }

    public async Task StopAsync(int orderId)
    {
        var shipment = await db.Shipments.SingleAsync(s => s.OrderId == orderId);
        shipment.Stopped = true;
        await db.SaveChangesAsync();
        log.LogInformation("Stopped shipment {ShipmentId} of order {OrderId}", shipment.Id, orderId);
    }
}
