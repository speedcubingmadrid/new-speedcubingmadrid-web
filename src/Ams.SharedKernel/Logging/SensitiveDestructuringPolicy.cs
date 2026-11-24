using Ams.SharedKernel.Security;
using Serilog.Core;
using Serilog.Events;

namespace Ams.SharedKernel.Logging;

/// <summary>
/// Serilog policy: when an object is destructured (<c>{@Value}</c>) and has <see cref="SensitiveAttribute"/> properties,
/// those are replaced with <c>***</c>. Objects without sensitive properties fall through to the default behaviour.
/// </summary>
public sealed class SensitiveDestructuringPolicy : IDestructuringPolicy
{
    public const string Mask = "***";

    public bool TryDestructure(object value, ILogEventPropertyValueFactory propertyValueFactory, out LogEventPropertyValue result)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(propertyValueFactory);

        var type = value.GetType();
        var sensitive = SensitiveProperties.Of(type);
        if (sensitive.Count == 0)
        {
            result = null!;
            return false;
        }

        var properties = new List<LogEventProperty>();
        foreach (var property in type.GetProperties().Where(p => p.CanRead && p.GetIndexParameters().Length == 0))
        {
            LogEventPropertyValue propertyValue;
            if (sensitive.Contains(property.Name))
            {
                propertyValue = new ScalarValue(Mask);
            }
            else
            {
                try
                {
                    propertyValue = propertyValueFactory.CreatePropertyValue(property.GetValue(value), destructureObjects: true);
                }
#pragma warning disable CA1031 // A throwing getter must never break logging.
                catch (Exception)
#pragma warning restore CA1031
                {
                    propertyValue = new ScalarValue("(unavailable)");
                }
            }

            properties.Add(new LogEventProperty(property.Name, propertyValue));
        }

        result = new StructureValue(properties, type.Name);
        return true;
    }
}
