using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Alpheon.Web.Components.Account;

internal static class DatabaseConnectionError
{
    public const string RegistrationMessage =
        "Hata: Hesap oluşturulamadı. SQL Server bağlantısı Windows kimliğiyle kurulamadı (SSPI). " +
        "SQL Server hizmetinin çalıştığını ve uygulamayı çalıştıran Windows hesabının Alpheon veritabanında yetkili olduğunu kontrol edip tekrar deneyin.";

    public const string UnexpectedRegistrationMessage =
        "Hata: Hesap oluşturulurken beklenmeyen bir hata oluştu. Bilgilerinizi kontrol edip tekrar deneyin.";

    public static bool IsConnectionFailure(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sqlException && IsSqlConnectionFailure(sqlException)) return true;
            if (current is TimeoutException) return true;
            if (current is DbException dbException && HasConnectionText(dbException.Message)) return true;
            if (current is DbUpdateException && current.InnerException is not null) continue;
        }

        return false;
    }

    private static bool IsSqlConnectionFailure(SqlException exception)
    {
        if (exception.Errors.Cast<SqlError>().Any(error => error.Number is -2 or -1 or 2 or 53 or 40 or 4060)) return true;
        return HasConnectionText(exception.Message);
    }

    private static bool HasConnectionText(string message) =>
        message.Contains("SSPI", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("Cannot generate SSPI context", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("SQL Server'a bağlantı", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("SQL Server bağlant", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("connection", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("bağlantı", StringComparison.OrdinalIgnoreCase);
}
