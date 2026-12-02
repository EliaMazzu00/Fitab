using System.Threading.RateLimiting;
using Fitab.Contracts;
using Fitab.Server.Api.Endpoint;
using Fitab.Server.Api.Live;
using Fitab.Server.Api.Sicurezza;
using Fitab.Server.Dati;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// --- Log ----------------------------------------------------------------------
// Le richieste si registrano senza query string: SignalR vi mette il token d'accesso.

var cartellaLog = builder.Configuration["Log:Cartella"];
if (string.IsNullOrWhiteSpace(cartellaLog)) cartellaLog = Path.Combine(AppContext.BaseDirectory, "logs");

builder.Services.AddSerilog(lc => lc
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
    .MinimumLevel.Override("Microsoft.Hosting.Lifetime", Serilog.Events.LogEventLevel.Information)
    .MinimumLevel.Override("System.Net.Http", Serilog.Events.LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .WriteTo.File(Path.Combine(cartellaLog, "api-.log"),
        rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14));

// --- Servizi ------------------------------------------------------------------

builder.Services.AddFitabServer(builder.Configuration);
builder.Services.AddMemoryCache(o => o.SizeLimit = 20_000);

builder.Services.Configure<OpzioniToken>(builder.Configuration.GetSection("Token"));
builder.Services.Configure<OpzioniWeb>(builder.Configuration.GetSection("Web"));
builder.Services.Configure<OpzioniAccesso>(builder.Configuration.GetSection("Accesso"));
builder.Services.Configure<OpzioniRete>(builder.Configuration.GetSection("Rete"));
builder.Services.AddSingleton<ServizioToken>();
builder.Services.AddSingleton<ServizioSessioni>();
builder.Services.AddSingleton<RicercaMiaSerata>();

var opzioniToken = builder.Configuration.GetSection("Token").Get<OpzioniToken>() ?? new OpzioniToken();
var opzioniWeb = builder.Configuration.GetSection("Web").Get<OpzioniWeb>() ?? new OpzioniWeb();
var opzioniRete = builder.Configuration.GetSection("Rete").Get<OpzioniRete>() ?? new OpzioniRete();
opzioniToken.ChiaveBytes(); // fallisce subito all'avvio se la chiave manca o e' debole

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = false;
        o.TokenValidationParameters = ServizioToken.Validazione(opzioniToken);
        o.Events = new JwtBearerEvents
        {
            // WebSocket non permette header: SignalR passa il token in query, solo sul hub.
            OnMessageReceived = ctx =>
            {
                var token = ctx.Request.Query["access_token"];
                if (!string.IsNullOrEmpty(token) && ctx.HttpContext.Request.Path.StartsWithSegments(Percorsi.HubLive))
                    ctx.Token = token;
                return Task.CompletedTask;
            }
        };
    });
builder.Services.AddAuthorization();

builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(opzioniWeb.Origini)
    .AllowCredentials()
    .WithMethods("GET", "POST", "PUT", "DELETE")
    .WithHeaders("Authorization", "Content-Type", "If-None-Match", "X-Requested-With", "X-SignalR-User-Agent")
    .WithExposedHeaders("ETag", "X-Fitab-Verificato")
    .SetPreflightMaxAge(TimeSpan.FromHours(1))));

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    // Tetto generale per IP: largo per chi usa l'app, stretto per chi la martella.
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
        RateLimitPartition.GetSlidingWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "?",
            _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = 600, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 6, QueueLimit = 0
            }));

    // Accesso e rinnovo: pochi tentativi per IP, prima ancora del blocco per tessera.
    o.AddPolicy(EndpointAccount.PoliticaAccesso, ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "?",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0
            }));
});

builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;
    o.Providers.Add<BrotliCompressionProvider>();
    o.Providers.Add<GzipCompressionProvider>();
});

builder.Services.AddSignalR(o =>
{
    o.MaximumReceiveMessageSize = 4 * 1024;
    o.EnableDetailedErrors = builder.Environment.IsDevelopment();
});
builder.Services.AddHostedService<DistributoreEventi>();

builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks()
    .AddDbContextCheck<FitabDb>("database");
builder.Services.AddOpenApi();

builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 64 * 1024);
builder.Services.Configure<IISServerOptions>(o => o.MaxRequestBodySize = 64 * 1024);

var app = builder.Build();

// --- Pipeline -----------------------------------------------------------------

app.UseIpReale(opzioniRete);

app.UseExceptionHandler(e => e.Run(async ctx =>
{
    var errore = ctx.Features.Get<IExceptionHandlerFeature>()?.Error;
    var (stato, tipo, titolo) = errore switch
    {
        FonteNonDisponibileException => (503, Percorsi.Problemi.FonteNonDisponibile, "FITAB non risponde, riprova fra poco."),
        BadHttpRequestException b => (b.StatusCode, "about:blank", "Richiesta non valida."),
        _ => (500, "about:blank", "Errore interno.")
    };

    ctx.Response.StatusCode = stato;
    await Results.Problem(statusCode: stato, type: tipo, title: titolo).ExecuteAsync(ctx);
}));

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseIntestazioniSicurezza();

// Niente compressione su risposte che contengono token o dati personali (BREACH).
app.UseWhen(ctx => !ctx.Request.Path.StartsWithSegments(Percorsi.Base + "/auth")
                   && !ctx.Request.Path.StartsWithSegments(Percorsi.Base + "/me"),
    b => b.UseResponseCompression());

app.UseSerilogRequestLogging(o =>
{
    o.MessageTemplate = "HTTP {RequestMethod} {RequestPath} → {StatusCode} in {Elapsed:0} ms";
});

app.UseCors();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

var api = app.MapGroup(Percorsi.Base);
api.MapEndpointDati();
api.MapEndpointAccount();

app.MapHub<HubLiveFitab>(Percorsi.HubLive);

// Salute: "live" a tutti (serve al bilanciatore/monitor), "ready" solo dalla rete interna.
// Con il Tunnel le richieste da Internet arrivano da 127.0.0.1: chi e' passato da
// Cloudflare non e' mai "interno", qualunque IP abbia.
var retiInterne = Rete.Reti(opzioniRete.RetiInterne);
app.MapHealthChecks("/health/live", new() { Predicate = _ => false });
app.MapHealthChecks("/health/ready").AddEndpointFilter(async (ctx, next) =>
    !Rete.DaCloudflare(ctx.HttpContext.Request)
    && Rete.In(ctx.HttpContext.Connection.RemoteIpAddress, retiInterne) ? await next(ctx) : Results.NotFound());

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();

    // In sviluppo il database si crea da solo; in produzione lo fa lo script di rilascio.
    await using var scope = app.Services.CreateAsyncScope();
    var fabbrica = scope.ServiceProvider.GetRequiredService<IDbContextFactory<FitabDb>>();
    await using var db = await fabbrica.CreateDbContextAsync();
    await db.Database.MigrateAsync();
}

app.Run();

public partial class Program;
