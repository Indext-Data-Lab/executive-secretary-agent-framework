using Indext.Stealth.Launcher;
using System.Windows.Forms;

Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);

ServerConfig config = ServerConfig.Load();
await StartupWizard.RunAsync(config);

InputSimulator actor = new InputSimulator();
CommandServer server = new CommandServer(actor, config);

var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

Task serverTask = server.StartAsync(cts.Token);
StartupWizard.WriteSuccess("Сервер слушает: " + config.Prefix);
Console.WriteLine("Ctrl+C для остановки.");
try { await serverTask; }
catch (OperationCanceledException) { }
