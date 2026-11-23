using System.Globalization;

namespace Ams.Membership.Domain;

/// <summary>Spanish formatting of the values that appear in membership e-mails (dates in Madrid time, amounts in euros).</summary>
internal static class MailFormat
{
    private static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es-ES");

    /// <summary><c>5 de marzo de 2027</c>, the Madrid calendar date of the instant (same date the account page shows).</summary>
    public static string Date(DateTimeOffset instant) => Date(MadridTime.DateOf(instant));

    public static string Date(DateOnly date) => date.ToString("d 'de' MMMM 'de' yyyy", Spanish);

    /// <summary><c>10,00 €</c>; other currencies show their ISO code instead of the symbol.</summary>
    public static string Amount(decimal amount, string currency = "eur")
    {
        var number = amount.ToString("N2", Spanish);
        return string.Equals(currency, "eur", StringComparison.OrdinalIgnoreCase)
            ? number + " €"
            : number + " " + currency.ToUpperInvariant();
    }
}
