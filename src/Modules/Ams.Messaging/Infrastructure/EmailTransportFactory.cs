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
        IEmailTransport transport = string.Equals(mail.Transport, "Smtp", StringComparison.OrdinalIgnoreCase)
            ? new SmtpEmailTransport(mail)
            : new FileEmailTransport(mail, sp.GetRequiredService<TimeProvider>());
        return app.Mode == AppMode.Staging
            ? new AllowListEmailTransport(transport, mail.AllowList, sp.GetRequiredService<ILogger<AllowListEmailTransport>>())
            : transport;
    }
}
