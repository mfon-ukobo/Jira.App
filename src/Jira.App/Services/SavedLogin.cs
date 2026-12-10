using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Jira.App.Services;

/// <summary>The refresh token and chosen site, kept between launches, encrypted for the current Windows user.</summary>
public record SavedLogin(string RefreshToken, string? SiteId)
{
    static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Jira.App", "login.bin");

    // shortcut: DPAPI is Windows-only, so other platforms never save the login; use the OS keychain there if needed.
    public static SavedLogin? Load()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(FilePath)) return null;
        try
        {
            var json = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), null, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<SavedLogin>(json);
        }
        catch (Exception e) when (e is CryptographicException or JsonException)
        {
            return null; // Written by another Windows user or corrupted: treat as logged out.
        }
    }

    public void Save()
    {
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllBytes(FilePath, ProtectedData.Protect(
            JsonSerializer.SerializeToUtf8Bytes(this), null, DataProtectionScope.CurrentUser));
    }

    public static void Delete() => File.Delete(FilePath);
}
