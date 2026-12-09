using Lumen.Engine;

WebApplication app = EngineHost.Build(EngineOptions.FromArgs(args));
await app.RunAsync().ConfigureAwait(false);
return 0;
