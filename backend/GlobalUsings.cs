// The Web SDK's implicit usings pull in Microsoft.Extensions.Logging.ILogger;
// this project logs exclusively through Serilog.
global using ILogger = Serilog.ILogger;
