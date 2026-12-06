using GooseSlackBridge.Execution;
using GooseSlackBridge.Slack;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SlackNet.Events;
using SlackNet.Extensions.DependencyInjection;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSystemd();
builder.Services.AddSingleton<GooseProcessRunner>();
builder.Services.AddSingleton<GooseSlashHandler>();
builder.Services.AddHostedService<SlackSocketHostedService>();
builder.Services.AddSlackNet(configuration => configuration
    .UseApiToken(builder.Configuration["Slack:BotToken"])
    .UseAppLevelToken(builder.Configuration["Slack:AppToken"])
    .RegisterSlashCommandHandler<GooseSlashHandler>("/goose")
    .RegisterEventHandler<MessageEvent, GooseSlashHandler>());

await builder.Build().RunAsync();

internal sealed class SlackSocketHostedService(IServiceProvider serviceProvider) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var socketClient = serviceProvider.SlackServices().GetSocketModeClient();
        await socketClient.Connect();
        await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
    }
}
