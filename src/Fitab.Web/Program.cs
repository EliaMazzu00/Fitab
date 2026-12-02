using Fitab.Client;
using Fitab.Data;
using Fitab.Data.Cache;
using Fitab.UI.Components;
using Fitab.UI.Servizi;
using Fitab.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.AspNetCore.Components.WebAssembly.Http;

// Fitab per il browser: stessa interfaccia dell'app (Fitab.UI), stessa API.

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<Routes>("#app");

var indirizzoApi = builder.Configuration["Api"] ?? "https://fitab-api.mazzuchelli.it/";

builder.Services.AddFitabClient(o =>
{
    o.BaseApi = new Uri(indirizzoApi);
    o.Dispositivo = Fitab.Contracts.TipoDispositivo.Web;

    // Il token di rinnovo e' un cookie HttpOnly dell'API: il browser lo manda solo se
    // la richiesta lo chiede esplicitamente.
    o.PreparaRichiestaAuth = r => r.SetBrowserRequestCredentials(BrowserRequestCredentials.Include);
});

builder.Services.AddSingleton<IDepositoRinnovo, DepositoRinnovoCookie>();
builder.Services.AddSingleton<ICacheStore, CacheLocalStorage>();
builder.Services.AddSingleton<FitabData>();

builder.Services.AddSingleton<IArchivioSicuro, ArchivioLocalStorage>();
builder.Services.AddSingleton<IPreferenze, PreferenzeLocalStorage>();
builder.Services.AddSingleton<AperturaEsterna, AperturaEsternaWeb>();
builder.Services.AddSingleton<SessioneUtente>();
builder.Services.AddSingleton<ServizioTema>();

await builder.Build().RunAsync();
