using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RbxMulti;

public sealed record Account(string Name, string ProtectedCookie);

public static class AccountStore
{
    // Fixed per-user location so rebuilding or moving the exe never loses accounts.
    static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RbxMulti", "accounts.json");
    // v1 kept the file next to the exe; still read from there once and migrate.
    static readonly string LegacyPath = Path.Combine(AppContext.BaseDirectory, "accounts.json");
    public static string StorePath => FilePath;
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("RbxMulti.v1");

    public static List<Account> Load()
    {
        string src = File.Exists(FilePath) ? FilePath : LegacyPath;
        if (!File.Exists(src)) return new();
        var list = JsonSerializer.Deserialize<List<Account>>(File.ReadAllText(src)) ?? new();
        if (src == LegacyPath && list.Count > 0) Save(list);
        return list;
    }

    public static void Save(List<Account> accounts)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(accounts, new JsonSerializerOptions { WriteIndented = true }));
    }

    // DPAPI, CurrentUser scope: the file only decrypts for this Windows user on this machine.
    public static string Protect(string cookie) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(cookie), Entropy, DataProtectionScope.CurrentUser));

    public static string Unprotect(string b64) =>
        Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(b64), Entropy, DataProtectionScope.CurrentUser));
}
