using System.Globalization;

namespace HospitalQueueSystem.Services;

/// <summary>
/// Centralized hospital clock locked to East Africa Time (UTC+3 / Africa/Addis_Ababa)
/// plus Gregorian-to-Ethiopian calendar (ዓ.ም.) conversion helpers.
/// </summary>
public static class HospitalClock
{
    private static readonly TimeZoneInfo EthiopiaTz = ResolveEthiopiaTimeZone();

    private static TimeZoneInfo ResolveEthiopiaTimeZone()
    {
        foreach (var id in new[] { "Africa/Addis_Ababa", "E. Africa Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch { /* try next */ }
        }
        return TimeZoneInfo.CreateCustomTimeZone("EAT", TimeSpan.FromHours(3), "East Africa Time", "EAT");
    }

    public static DateTime UtcNow => DateTime.UtcNow;

    public static DateTime LocalNow => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, EthiopiaTz);

    public static DateOnly Today => DateOnly.FromDateTime(LocalNow);

    public static DateTime ToLocal(DateTime utcDateTime)
    {
        var utc = utcDateTime.Kind == DateTimeKind.Utc
            ? utcDateTime
            : DateTime.SpecifyKind(utcDateTime, DateTimeKind.Utc);
        return TimeZoneInfo.ConvertTimeFromUtc(utc, EthiopiaTz);
    }

    public static DateTime ToUtcFromLocal(DateOnly date, TimeOnly time)
    {
        var unspecified = DateTime.SpecifyKind(date.ToDateTime(time), DateTimeKind.Unspecified);
        return TimeZoneInfo.ConvertTimeToUtc(unspecified, EthiopiaTz);
    }

    private static readonly string[] EthiopianMonthsAm =
    {
        "መስከረም", "ጥቅምት", "ኅዳር", "ታኅሣሥ", "ጥር", "የካቲት",
        "መጋቢት", "ሚያዝያ", "ግንቦት", "ሰኔ", "ሐምሌ", "ነሐሴ", "ጳጉሜን"
    };

    private static readonly string[] EthiopianMonthsEn =
    {
        "Meskerem", "Tikimt", "Hidar", "Tahsas", "Tir", "Yekatit",
        "Megabit", "Miyazya", "Ginbot", "Sene", "Hamle", "Nehase", "Pagume"
    };

    /// <summary>Converts a Gregorian date into Ethiopian Calendar (JDN algorithm).</summary>
    public static (int Year, int Month, int Day) ToEthiopianDate(DateOnly gDate)
    {
        int y = gDate.Year, m = gDate.Month, d = gDate.Day;
        int a = (14 - m) / 12;
        int y2 = y + 4800 - a;
        int m2 = m + 12 * a - 3;
        int jdn = d + (153 * m2 + 2) / 5 + 365 * y2 + y2 / 4 - y2 / 100 + y2 / 400 - 32045;

        const int ethiopianEpoch = 1723856;
        int r = (jdn - ethiopianEpoch) % 1461;
        if (r < 0) r += 1461;
        int n = (r % 365) + 365 * (r / 1460);

        int eYear = 4 * ((jdn - ethiopianEpoch) / 1461) + (r / 365) - (r / 1460);
        int eMonth = (n / 30) + 1;
        int eDay = (n % 30) + 1;
        return (eYear, eMonth, eDay);
    }

    public static string FormatEthiopian(DateOnly gDate, bool isAmharic)
    {
        var (y, m, d) = ToEthiopianDate(gDate);
        var idx = Math.Clamp(m - 1, 0, 12);
        return isAmharic
            ? $"{EthiopianMonthsAm[idx]} {d}፣ {y} ዓ.ም."
            : $"{EthiopianMonthsEn[idx]} {d}, {y} E.C.";
    }

    public static string FormatEthiopianNow(bool isAmharic) =>
        FormatEthiopian(Today, isAmharic);

    /// <summary>Validates Ethiopian mobile numbers: 09XXXXXXXX, 07XXXXXXXX, +2519XXXXXXXX, +2517XXXXXXXX.</summary>
    public static bool IsValidEthiopianPhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone)) return false;
        var digits = new string(phone.Where(c => char.IsDigit(c) || c == '+').ToArray());
        if (digits.StartsWith("+251") && digits.Length == 13)
            return digits[4] is '9' or '7';
        if (digits.StartsWith("251") && digits.Length == 12)
            return digits[3] is '9' or '7';
        if (digits.StartsWith("0") && digits.Length == 10)
            return digits[1] is '9' or '7';
        return false;
    }

    public static string NormalizePhone(string phone)
    {
        var digits = new string(phone.Where(c => char.IsDigit(c) || c == '+').ToArray());
        if (digits.StartsWith("+251") && digits.Length == 13)
            return "0" + digits[4..];
        if (digits.StartsWith("251") && digits.Length == 12)
            return "0" + digits[3..];
        return digits.Trim();
    }

    public static string FormatDateTime(DateTime utcDateTime, bool isAmharic)
    {
        var local = ToLocal(utcDateTime);
        return local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }
}
