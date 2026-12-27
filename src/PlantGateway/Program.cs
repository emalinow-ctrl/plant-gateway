using PlantGateway;
using PlantGateway.Modbus;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.Configure<GatewayOptions>(builder.Configuration.GetSection(GatewayOptions.Section));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<Func<GatewayOptions, IRegisterReader>>(_ =>
    o => new ModbusTcpClient(o.Host, o.Port, o.UnitId, TimeSpan.FromMilliseconds(o.TimeoutMs)));
builder.Services.AddHostedService<GatewayWorker>();

// Runs as a Windows service when installed with sc.exe, or as a systemd unit on Linux; a console app otherwise.
builder.Services.AddWindowsService(o => o.ServiceName = "PlantGateway");
builder.Services.AddSystemd();

builder.Build().Run();
