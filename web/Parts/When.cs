using System.Globalization;

namespace Diffra.Web.Parts;

/// <summary>Writes a time the same way everywhere, in UTC.</summary>
public static class When
{
    public static string Of(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
