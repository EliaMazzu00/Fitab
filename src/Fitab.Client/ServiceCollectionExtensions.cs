using Fitab.Core.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Fitab.Client;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registra il client della nostra API come implementazione di <see cref="IFitabApi"/>.
    /// L'host registra anche un <see cref="IDepositoRinnovo"/> adatto alla piattaforma.
    /// </summary>
    public static IServiceCollection AddFitabClient(this IServiceCollection services, Action<OpzioniClient> configura)
    {
        var opzioni = new OpzioniClient();
        configura(opzioni);
        services.AddSingleton(opzioni);

        services.AddHttpClient(ServizioAccesso.ClientHttp, h =>
        {
            h.BaseAddress = opzioni.BaseApi;
            h.Timeout = opzioni.Timeout;
        });

        services.AddHttpClient<IFitabApi, FitabApiRemota>(h =>
        {
            h.BaseAddress = opzioni.BaseApi;
            h.Timeout = opzioni.Timeout;
        });

        services.AddSingleton<ServizioAccesso>();
        services.AddSingleton<NotificheLive>();
        return services;
    }
}
