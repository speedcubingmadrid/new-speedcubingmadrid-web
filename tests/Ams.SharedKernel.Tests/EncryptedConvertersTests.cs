using Ams.SharedKernel.Security;
using Microsoft.AspNetCore.DataProtection;

namespace Ams.SharedKernel.Tests;

public class EncryptedConvertersTests
{
    private static readonly EphemeralDataProtectionProvider Provider = new();

    [Fact]
    public void String_round_trips_and_is_not_stored_in_clear()
    {
        var converter = new EncryptedStringConverter(Provider.CreateProtector("Ams.Identity.accounts.nif"));

        var stored = (string)converter.ConvertToProvider("12345678Z")!;
        var restored = (string)converter.ConvertFromProvider(stored)!;

        Assert.DoesNotContain("12345678Z", stored, StringComparison.Ordinal);
        Assert.Equal("12345678Z", restored);
    }

    [Fact]
    public void Date_round_trips()
    {
        var converter = new EncryptedDateConverter(Provider.CreateProtector("Ams.Identity.accounts.birth_date"));
        var date = new DateOnly(2012, 3, 9);

        var stored = (string)converter.ConvertToProvider(date)!;

        Assert.Equal(date, (DateOnly)converter.ConvertFromProvider(stored)!);
        Assert.DoesNotContain("2012", stored, StringComparison.Ordinal);
    }

    [Fact]
    public void A_different_purpose_cannot_decrypt()
    {
        var writer = new EncryptedStringConverter(Provider.CreateProtector("Ams.Identity.accounts.nif"));
        var reader = new EncryptedStringConverter(Provider.CreateProtector("Ams.Identity.accounts.phone"));
        var stored = (string)writer.ConvertToProvider("secret")!;

        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => reader.ConvertFromProvider(stored));
    }

    [Fact]
    public void Unicode_text_round_trips_and_equal_values_encrypt_differently()
    {
        var converter = new EncryptedStringConverter(Provider.CreateProtector("Ams.Membership.members.guardian_name"));

        var first = (string)converter.ConvertToProvider("María Núñez-Ibáñez 日本")!;
        var second = (string)converter.ConvertToProvider("María Núñez-Ibáñez 日本")!;

        Assert.NotEqual(first, second);
        Assert.Equal("María Núñez-Ibáñez 日本", (string)converter.ConvertFromProvider(first)!);
    }

    [Fact]
    public void A_tampered_cipher_text_is_rejected()
    {
        var converter = new EncryptedStringConverter(Provider.CreateProtector("Ams.Membership.members.phone"));
        var stored = (string)converter.ConvertToProvider("600123123")!;
        var tampered = stored[..^4] + (stored.EndsWith("AAAA", StringComparison.Ordinal) ? "BBBB" : "AAAA");

        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => converter.ConvertFromProvider(tampered));
    }

    // Restore drill (M6.5): data written by one process must decrypt in a new process that only has the key ring files.
    [Fact]
    public void A_restored_key_ring_decrypts_old_data_and_a_fresh_one_does_not()
    {
        var keys = Directory.CreateTempSubdirectory("ams-keys-");
        var empty = Directory.CreateTempSubdirectory("ams-keys-empty-");
        try
        {
            IDataProtectionProvider Create(DirectoryInfo dir, string app) =>
                DataProtectionProvider.Create(dir, b => b.SetApplicationName(app));

            var original = new EncryptedStringConverter(Create(keys, "Ams").CreateProtector("Ams.Membership.members.nif"));
            var stored = (string)original.ConvertToProvider("12345678Z")!;

            var restored = new EncryptedStringConverter(Create(keys, "Ams").CreateProtector("Ams.Membership.members.nif"));
            Assert.Equal("12345678Z", (string)restored.ConvertFromProvider(stored)!);

            var lost = new EncryptedStringConverter(Create(empty, "Ams").CreateProtector("Ams.Membership.members.nif"));
            Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => lost.ConvertFromProvider(stored));

            var otherApp = new EncryptedStringConverter(Create(keys, "Other").CreateProtector("Ams.Membership.members.nif"));
            Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => otherApp.ConvertFromProvider(stored));
        }
        finally
        {
            keys.Delete(true);
            empty.Delete(true);
        }
    }
}
