using Kiosk.Agent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// TIM Kiosk agenti: Windows xizmati sifatida LocalSystem nomidan ishlaydi.
var options = AgentOptions.Load();

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(service => service.ServiceName = options.ServiceName);
builder.Logging.AddProvider(new FileLoggerProvider(AgentOptions.LogsDir));

var state = new AgentState();
// Siyosatdagi dastur nomlari (excel.exe) shu kompyuterdagi haqiqiy yo'llarga aylantiriladi.
state.PolicyAdapter = policy => AppCatalog.CreateResolver(options).Apply(policy);
state.LoadPolicy(); // Server bilan aloqa bo'lmasa ham oxirgi siyosat darhol kuchga kiradi.
state.SetEnrolled(AgentHttp.ReadToken() is not null);

builder.Services.AddSingleton(options);
builder.Services.AddSingleton(state);
builder.Services.AddSingleton<DeleteGuard>();
builder.Services.AddSingleton<RecycleService>();
builder.Services.AddHostedService(services => services.GetRequiredService<RecycleService>());
builder.Services.AddSingleton<CommandRunner>();
builder.Services.AddSingleton<FileService>();
builder.Services.AddHostedService<AppCatalog>();
builder.Services.AddHostedService<ShellPipe>();
builder.Services.AddHostedService<Enforcer>();
builder.Services.AddHostedService<ServerLink>();
builder.Services.AddHostedService<UpdateService>();

var host = builder.Build();
host.Services.GetRequiredService<ILogger<Program>>()
    .LogInformation("TIM Kiosk agenti {Version} ishga tushdi. Kiosk foydalanuvchisi: {User}", AgentOptions.Version, options.KioskUser);
host.Run();
