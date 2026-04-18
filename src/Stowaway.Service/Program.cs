using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Stowaway.Service;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "Stowaway";
});

builder.Services.AddSingleton<StowawayWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<StowawayWorker>());

var host = builder.Build();
host.Run();
