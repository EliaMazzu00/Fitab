using Fitab.App.Piattaforma;
using Fitab.Client;
using Fitab.Data;
using Fitab.UI.Servizi;
using Microsoft.Extensions.Logging;

namespace Fitab.App;

public static class MauiProgram
{
	/// <summary>
	/// Indirizzo della nostra API. Dalla 3.0 l'app non parla piu' con cms.fitab.it:
	/// tutto passa dal server ponte, che tiene i dati pronti e protegge le credenziali.
	/// </summary>
	private const string IndirizzoApi = "https://fitab.api.mazzuchelli.it/";

	public static MauiApp CreateMauiApp()
	{
		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.ConfigureFonts(fonts =>
			{
				fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
			});

		builder.Services.AddMauiBlazorWebView();

		// Client della nostra API: implementa la stessa IFitabApi di prima, quindi
		// cache, pagine e polling non cambiano.
		builder.Services.AddFitabClient(o =>
		{
#if DEBUG && WINDOWS
			o.BaseApi = new Uri("https://localhost:7181/");
#else
			o.BaseApi = new Uri(IndirizzoApi);
#endif
			o.Dispositivo = Fitab.Contracts.TipoDispositivo.App;
		});

		// Cache locale: l'app deve restare consultabile senza rete.
		builder.Services.AddFitabData(FileSystem.AppDataDirectory);

		// Servizi di piattaforma e sessione del tesserato.
		builder.Services.AddSingleton<IArchivioSicuro, ArchivioSicuroMaui>();
		builder.Services.AddSingleton<IPreferenze, PreferenzeMaui>();
		builder.Services.AddSingleton<IDepositoRinnovo, DepositoRinnovoMaui>();
		builder.Services.AddSingleton<AperturaEsterna, AperturaEsternaMaui>();
		builder.Services.AddSingleton<SessioneUtente>();
		builder.Services.AddSingleton<ServizioTema>();

#if DEBUG
		builder.Services.AddBlazorWebViewDeveloperTools();
		builder.Logging.AddDebug();
#endif

		return builder.Build();
	}
}
