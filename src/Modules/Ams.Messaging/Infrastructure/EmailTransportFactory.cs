using Ams.Messaging.Contracts;
using Ams.SharedKernel.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ams.Messaging.Infrastructure;

internal static class EmailTransportFactory
{
    public static IEmailTransport Create(IServiceProvider sp)
    {
        var mail = sp.GetRequiredService<MailOptions>();
        var app = sp.GetRequiredService<IOptions<AppOptions>>().Value;
        IEmailTransport transport = mail.Transport.ToUpperInvariant() switch
        {
            "SMTP" => new SmtpEmailTransport(mail),
            "GMAIL" => new GmailEmailTransport(sp.GetRequiredService<Ams.Google.IGmailClient>(), mail, sp.GetRequiredService<TimeProvider>()),
            _ => new FileEmailTransport(mail, sp.GetRequiredService<TimeProvider>()),
        };
        return app.Mode == AppMode.Staging
            ? new AllowListEmailTransport(transport, mail.AllowList, sp.GetRequiredService<ILogger<AllowListEmailTransport>>())
            : transport;
    }
}
