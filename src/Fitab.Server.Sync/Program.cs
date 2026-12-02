using Fitab.Server.Dati;
using Fitab.Server.Sync;
using Fitab.Server.Sync.Lavori;
using Serilog;

// Worker di sincronizzazione FITAB → FitabDb.
// In produzione gira come servizio Windows ("FitabSync") su srv-web.

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddWindowsService(o => o.ServiceName = "FitabSync");

var cartellaLog = builder.Configuration["Log:Cartella"] ?? Path.Combine(AppContext.BaseDirectory, "logs");
builder.Services.AddSerilog(lc => lc
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
    .MinimumLevel.Override("System.Net.Http", Serilog.Events.LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .WriteTo.File(Path.Combine(cartellaLog, "sync-.log"),
        rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14));

builder.Services.AddFitabServer(builder.Configuration);

builder.Services.AddSingleton<AggiornatoreLive>();

// Ogni lavoro ha il suo ritmo; l'ordine qui e' quello di partenza al primo avvio.
builder.Services.AddSingleton<Lavoro, LavoroAnagrafiche>();
builder.Services.AddSingleton<Lavoro, LavoroNewsCalendario>();
builder.Services.AddSingleton<Lavoro, LavoroCalendarioStorico>();
builder.Services.AddSingleton<Lavoro, LavoroLiveElenco>();
builder.Services.AddSingleton<Lavoro, LavoroLiveInCorso>();
builder.Services.AddSingleton<Lavoro, LavoroLiveRecenti>();
builder.Services.AddSingleton<Lavoro, LavoroClassificheCircoli>();
builder.Services.AddSingleton<Lavoro, LavoroClassificaNazionale>();
builder.Services.AddSingleton<Lavoro, LavoroDatiPersonali>();
builder.Services.AddSingleton<Lavoro, LavoroAllegati>();
builder.Services.AddSingleton<Lavoro, LavoroPulizia>();
builder.Services.AddSingleton<Lavoro, LavoroSonda>();

builder.Services.AddHostedService<Pianificatore>();

var host = builder.Build();
host.Run();
