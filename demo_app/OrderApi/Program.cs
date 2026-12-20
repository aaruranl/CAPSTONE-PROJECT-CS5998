using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;
using OrderApi;
using OrderApi.Data;
using OrderApi.Endpoints;
using OrderApi.Logging;
using OrderApi.Services;
using Serilog;
using Serilog.Events;
using Serilog.Filters;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

var connection = config.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Set ConnectionStrings:DefaultConnection in appsettings.json (see appsettings.example.json).");
if (!builder.Environment.IsDevelopment() && string.IsNullOrWhiteSpace(config[ApiKeyCheck.Setting]))
    throw new InvalidOperationException("Set ApiKey: outside development the API must not be open to everyone.");

// ---- logging: the screen shows everything; the FILE and the anomaly detector get only the
// app's own lines. Those lines leave the app, and framework messages can contain the database address.
var shipper = LogShipper.FromSettings(config);  // null when LogShipping:Url is empty
if (shipper is not null)
    builder.Services.AddHostedService(_ => shipper);  // sends the lines in the background

builder.Services.AddSerilog(logging => logging
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .WriteTo.Logger(own =>
    {
        own.Filter.ByIncludingOnly(Matching.FromSource(nameof(OrderApi)))
           .WriteTo.File(new LogLineFormatter(), Path.Combine(builder.Environment.ContentRootPath, config["Logs:Folder"] ?? "logs", "orderapi-.log"),
               rollingInterval: RollingInterval.Day, rollOnFileSizeLimit: true,
               fileSizeLimitBytes: 20 * 1024 * 1024, retainedFileCountLimit: 20);  // at most 400 MB: Azure's free tier has 1 GB of disk
        if (shipper is not null)
            own.WriteTo.Sink(shipper);
    }),
    preserveStaticLogger: true);  // each app has its own logger (the tests start several at once)

// ---- services
builder.Services.AddDbContext<AppDb>(options => options.UseNpgsql(connection));
builder.Services.AddSingleton<IPaymentGateway, SimulatedPaymentGateway>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<FaultSwitch>();  // one switch for the whole app (POST /faults/{name})
builder.Services.AddScoped<StockService>();
builder.Services.AddScoped<PaymentService>();
builder.Services.AddScoped<ShippingService>();
builder.Services.AddScoped<NotificationService>();
builder.Services.AddScoped<OrderService>();
builder.Services.AddScoped<ProductService>();

// A broken request body is answered with 400 in every environment (development would crash instead)
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 64 * 1024);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(swagger =>
{
    swagger.AddSecurityDefinition("ApiKey", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = ApiKeyCheck.Header,
    });
    swagger.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("ApiKey", document)] = [],
    });
});

var app = builder.Build();

// ---- the order matters: each request passes these from top to bottom
app.UseSwagger();                      // the test page, before the logging so it makes no log lines
app.UseSwaggerUI();
app.UseRouting();                      // which endpoint is it? (the next two need to know)
app.UseMiddleware<RequestLog>();       // request ID + first and last line
app.UseMiddleware<ApiKeyCheck>();
app.MapApi();

app.Run();
