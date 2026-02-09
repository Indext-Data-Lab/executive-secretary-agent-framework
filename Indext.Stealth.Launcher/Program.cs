using Indext.Stealth.Launcher;
using System.Windows.Forms;

Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);

ServerConfig config = ServerConfig.Load();
InputSimulator actor = new InputSimulator();
CommandServer server = new CommandServer(actor, config);

var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

Task serverTask = server.StartAsync(cts.Token);
Console.WriteLine("Ctrl+C to stop.");
try { await serverTask; }
catch (OperationCanceledException) { }
