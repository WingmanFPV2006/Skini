using System.Text;
using System.Text.RegularExpressions;
using Skini.Common;

namespace Skini.Core;

public static class Rules
{
    public static string Login(string login)
    {
        var value = login.Trim().ToLowerInvariant();
        if (!Regex.IsMatch(value, "^[a-z0-9][a-z0-9_.-]{2,31}$"))
            throw new DomainException(400, "Логин: 3–32 латинских символа, цифры, точка, дефис или подчёркивание.");
        return value;
    }

    public static void Password(string password)
    {
        if (password.Length is < 12 or > 128)
            throw new DomainException(400, "Пароль должен содержать от 12 до 128 символов.");
    }

    public static string Name(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 80)
            throw new DomainException(400, "Отображаемое имя обязательно, максимум 80 символов.");
        return name.Trim();
    }

    public static void Role(UserRole role)
    {
        if (!Enum.IsDefined(role)) throw new DomainException(400, "Неизвестная роль.");
    }

    public static DateTime? Expiry(int? hours, DateTime now)
    {
        if (hours is null) return null;
        if (hours is not (1 or 24 or 168)) throw new DomainException(400, "Срок: 1, 24, 168 часов или null.");
        return now.AddHours(hours.Value);
    }

    public static void Entry(CreateEntryRequest request)
    {
        if (request.Title.Length > 120) throw new DomainException(400, "Заголовок длиннее 120 символов.");
        if (request.Kind == EntryKind.Text)
        {
            if (string.IsNullOrWhiteSpace(request.Body) || Encoding.UTF8.GetByteCount(request.Body) > 65536)
                throw new DomainException(400, "Нужен непустой текст размером до 64 KiB UTF-8.");
        }
        else if (request.Kind == EntryKind.Link)
        {
            if (request.Body is null || request.Body.Length > 4096 || request.Body.Any(char.IsWhiteSpace)
                || !Uri.TryCreate(request.Body, UriKind.Absolute, out var uri)
                || uri.Scheme is not ("http" or "https") || string.IsNullOrEmpty(uri.Host))
                throw new DomainException(400, "Нужна абсолютная ссылка http/https без пробелов.");
        }
        else throw new DomainException(400, "Тип записи: text или link. Для файла используйте загрузку.");
    }
}
