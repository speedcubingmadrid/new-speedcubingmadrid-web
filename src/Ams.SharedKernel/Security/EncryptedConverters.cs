using System.Globalization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Ams.SharedKernel.Security;

/// <summary>Encrypts a string column with ASP.NET Data Protection. Use one purpose per column, e.g. <c>Ams.Identity.accounts.nif</c>.</summary>
public sealed class EncryptedStringConverter(IDataProtector protector)
    : ValueConverter<string, string>(
        plain => protector.Protect(plain),
        cipher => protector.Unprotect(cipher));

/// <summary>Encrypts a <see cref="DateOnly"/> (stored as an encrypted ISO-8601 string). Cannot be filtered in SQL (Q-002).</summary>
public sealed class EncryptedDateConverter(IDataProtector protector)
    : ValueConverter<DateOnly, string>(
        date => protector.Protect(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        cipher => DateOnly.ParseExact(protector.Unprotect(cipher), "yyyy-MM-dd", CultureInfo.InvariantCulture));

public static class EncryptedPropertyExtensions
{
    /// <summary>
    /// Stores the property encrypted. Call from <c>OnModelCreating</c> with the provider injected into the DbContext.
    /// Encrypted columns need <c>HasMaxLength</c> large enough for the cipher text (about 3x the plain length + 100).
    /// </summary>
    public static PropertyBuilder<string> HasEncryptedConversion(
        this PropertyBuilder<string> property, IDataProtectionProvider provider, string purpose)
    {
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(provider);
        return property.HasConversion(new EncryptedStringConverter(provider.CreateProtector(purpose)));
    }

    public static PropertyBuilder<DateOnly> HasEncryptedConversion(
        this PropertyBuilder<DateOnly> property, IDataProtectionProvider provider, string purpose)
    {
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(provider);
        return property.HasConversion(new EncryptedDateConverter(provider.CreateProtector(purpose)));
    }
}
