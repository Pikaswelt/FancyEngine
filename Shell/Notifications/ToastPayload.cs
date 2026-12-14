using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;

namespace FancyEngine;

internal sealed record ToastAction(string Content, string Arguments, string ActivationType);

internal sealed record ToastLaunch(
    string? Launch,
    string ActivationType,
    string? HandlerType = null,
    IReadOnlyList<ToastAction>? Actions = null);

internal static class WinSqlite
{
    public const int SQLITE_OK = 0;
    public const int SQLITE_ROW = 100;
    public const int SQLITE_OPEN_READONLY = 1;
    public static readonly IntPtr SQLITE_TRANSIENT = new(-1);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern int sqlite3_busy_timeout(IntPtr db, int ms);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern int sqlite3_prepare16_v2(IntPtr db, [MarshalAs(UnmanagedType.LPWStr)] string sql, int nByte, out IntPtr stmt, IntPtr tail);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern int sqlite3_bind_int64(IntPtr stmt, int idx, long val);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern int sqlite3_bind_text16(IntPtr stmt, int idx, [MarshalAs(UnmanagedType.LPWStr)] string val, int n, IntPtr destructor);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern int sqlite3_step(IntPtr stmt);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern long sqlite3_column_int64(IntPtr stmt, int col);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern IntPtr sqlite3_column_text16(IntPtr stmt, int col);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern IntPtr sqlite3_column_blob(IntPtr stmt, int col);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern int sqlite3_column_bytes(IntPtr stmt, int col);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern int sqlite3_finalize(IntPtr stmt);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern int sqlite3_close(IntPtr db);
}

internal static class ToastPayload
{
    static readonly string DbPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Microsoft", "Windows", "Notifications", "wpndatabase.db");

    const string QueryByIdSql =
        "select n.Id, h.HandlerType, n.Payload from Notification n " +
        "left join NotificationHandler h on h.RecordId = n.HandlerId " +
        "where n.Id = ?1 limit 1";

    const string QueryByAumidSql =
        "select n.Id, h.HandlerType, n.Payload from Notification n " +
        "join NotificationHandler h on h.RecordId = n.HandlerId " +
        "where h.PrimaryId = ?1 and n.Type = 'toast' " +
        "order by n.ArrivalTime desc limit 15";

    /// <summary>Liest launch-Argument, activationType, HandlerType und Action-Buttons aus der Windows-Benachrichtigungs-DB.</summary>
    public static ToastLaunch? Find(uint id, string aumid, string title)
    {
        if (!File.Exists(DbPath))
            return null;

        IntPtr db = IntPtr.Zero;
        try
        {
            var utf8Path = Encoding.UTF8.GetBytes(DbPath + "\0");
            if (WinSqlite.sqlite3_open_v2(utf8Path, out db, WinSqlite.SQLITE_OPEN_READONLY, IntPtr.Zero) != WinSqlite.SQLITE_OK || db == IntPtr.Zero)
                return null;

            WinSqlite.sqlite3_busy_timeout(db, 150);

            // 1) Exakte Suche per Windows Notification.Id (O(1), unabhängig von AUMID-Schreibweise)
            if (id != 0)
            {
                var exact = QueryById(db, id);
                if (exact != null) return exact;
            }

            // 2) Fallback: Suche über PrimaryId (AUMID) + Titel
            if (!string.IsNullOrWhiteSpace(aumid))
                return QueryByAumid(db, id, aumid, title);

            return null;
        }
        catch (Exception ex)
        {
            Config.Log(ex);
            return null;
        }
        finally
        {
            if (db != IntPtr.Zero) WinSqlite.sqlite3_close(db);
        }
    }

    static ToastLaunch? QueryById(IntPtr db, uint id)
    {
        IntPtr stmt = IntPtr.Zero;
        try
        {
            if (WinSqlite.sqlite3_prepare16_v2(db, QueryByIdSql, -1, out stmt, IntPtr.Zero) != WinSqlite.SQLITE_OK || stmt == IntPtr.Zero)
                return null;
            if (WinSqlite.sqlite3_bind_int64(stmt, 1, id) != WinSqlite.SQLITE_OK)
                return null;
            if (WinSqlite.sqlite3_step(stmt) != WinSqlite.SQLITE_ROW)
                return null;

            var handlerType = ReadText(stmt, 1);
            var xml = ReadPayloadXml(stmt, 2);
            return ParsePayload(xml, handlerType, out _);
        }
        finally
        {
            if (stmt != IntPtr.Zero) WinSqlite.sqlite3_finalize(stmt);
        }
    }

    static ToastLaunch? QueryByAumid(IntPtr db, uint id, string aumid, string title)
    {
        IntPtr stmt = IntPtr.Zero;
        try
        {
            if (WinSqlite.sqlite3_prepare16_v2(db, QueryByAumidSql, -1, out stmt, IntPtr.Zero) != WinSqlite.SQLITE_OK || stmt == IntPtr.Zero)
                return null;
            if (WinSqlite.sqlite3_bind_text16(stmt, 1, aumid, -1, WinSqlite.SQLITE_TRANSIENT) != WinSqlite.SQLITE_OK)
                return null;

            var trimmedTitle = title.Trim();
            ToastLaunch? titleMatch = null;

            while (WinSqlite.sqlite3_step(stmt) == WinSqlite.SQLITE_ROW)
            {
                long rowId = WinSqlite.sqlite3_column_int64(stmt, 0);
                var handlerType = ReadText(stmt, 1);
                var xml = ReadPayloadXml(stmt, 2);

                bool isExactId = id != 0 && rowId == id;
                if (!isExactId && (titleMatch != null || trimmedTitle.Length == 0))
                    continue;
                if (!isExactId && (string.IsNullOrEmpty(xml) || !xml.Contains(trimmedTitle, StringComparison.Ordinal)))
                    continue;

                var parsed = ParsePayload(xml, handlerType, out var doc);
                if (parsed == null) continue;

                if (isExactId)
                    return parsed;

                if (doc != null)
                {
                    bool hasTitle = doc.Descendants()
                        .Where(e => string.Equals(e.Name.LocalName, "text", StringComparison.OrdinalIgnoreCase))
                        .Any(e => string.Equals(e.Value.Trim(), trimmedTitle, StringComparison.Ordinal));
                    if (hasTitle)
                        titleMatch = parsed;
                }
            }

            return titleMatch;
        }
        finally
        {
            if (stmt != IntPtr.Zero) WinSqlite.sqlite3_finalize(stmt);
        }
    }

    static string? ReadText(IntPtr stmt, int col)
    {
        IntPtr ptr = WinSqlite.sqlite3_column_text16(stmt, col);
        return ptr == IntPtr.Zero ? null : Marshal.PtrToStringUni(ptr);
    }

    static string? ReadPayloadXml(IntPtr stmt, int col)
    {
        IntPtr blobPtr = WinSqlite.sqlite3_column_blob(stmt, col);
        int bytes = WinSqlite.sqlite3_column_bytes(stmt, col);
        if (blobPtr == IntPtr.Zero || bytes <= 0)
            return null;

        var buf = new byte[bytes];
        Marshal.Copy(blobPtr, buf, 0, bytes);
        var xml = Encoding.UTF8.GetString(buf).Trim('\0', '\uFEFF', ' ', '\t', '\r', '\n');
        return xml.Length == 0 ? null : xml;
    }

    static ToastLaunch? ParsePayload(string? xml, string? handlerType, out XDocument? doc)
    {
        doc = null;
        if (string.IsNullOrEmpty(xml))
            return string.IsNullOrWhiteSpace(handlerType) ? null : new ToastLaunch(null, "foreground", handlerType);

        try
        {
            doc = XDocument.Parse(xml);
            var root = doc.Root;
            if (root == null) return null;

            var launchAttr = root.Attribute("launch")?.Value;
            var launch = string.IsNullOrWhiteSpace(launchAttr) ? null : launchAttr;
            var actAttr = root.Attribute("activationType")?.Value;
            var activationType = string.IsNullOrWhiteSpace(actAttr) ? "foreground" : actAttr.Trim();

            var actions = new List<ToastAction>();
            foreach (var el in doc.Descendants().Where(e => string.Equals(e.Name.LocalName, "action", StringComparison.OrdinalIgnoreCase)))
            {
                var placement = el.Attribute("placement")?.Value;
                if (string.Equals(placement, "contextMenu", StringComparison.OrdinalIgnoreCase))
                    continue;

                var aType = el.Attribute("activationType")?.Value?.Trim();
                if (string.IsNullOrEmpty(aType)) aType = "foreground";
                if (string.Equals(aType, "system", StringComparison.OrdinalIgnoreCase))
                    continue;

                var content = el.Attribute("content")?.Value?.Trim();
                var arguments = el.Attribute("arguments")?.Value ?? "";
                if (string.IsNullOrWhiteSpace(content))
                    continue;

                // Chrome-Standard-Schließen/Einstellungen-Buttons nicht doppelt neben unserem ✕ anzeigen
                if (string.Equals(aType, "background", StringComparison.OrdinalIgnoreCase) &&
                    (content.Equals("Schließen", StringComparison.OrdinalIgnoreCase) ||
                     content.Equals("Close", StringComparison.OrdinalIgnoreCase) ||
                     content.Equals("Dismiss", StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (content.Contains("Benachrichtigungseinstellungen", StringComparison.OrdinalIgnoreCase) ||
                    content.Contains("Notification settings", StringComparison.OrdinalIgnoreCase))
                    continue;

                actions.Add(new ToastAction(content, arguments, aType));
                if (actions.Count >= 3) break;
            }

            return new ToastLaunch(launch, activationType, handlerType, actions.Count > 0 ? actions : null);
        }
        catch
        {
            return string.IsNullOrWhiteSpace(handlerType) ? null : new ToastLaunch(null, "foreground", handlerType);
        }
    }
}
