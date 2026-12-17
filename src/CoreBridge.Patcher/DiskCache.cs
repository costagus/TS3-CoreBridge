using System.Buffers;
using System.Security.Cryptography;

namespace CoreBridge.Patcher;

public static class DiskCache
{
    private const int HashBufferSize = 1024 * 1024;

    public static string ComputeCacheKey(byte[] originalDllBytes, byte[] manifestBytes)
    {
        Span<byte> origHash = stackalloc byte[32];
        Span<byte> manifestHash = stackalloc byte[32];
        SHA256.HashData(originalDllBytes, origHash);
        SHA256.HashData(manifestBytes, manifestHash);
        return FormatCacheKey(origHash, manifestHash);
    }

    public static string ComputeCacheKey(string inputDllPath, byte[] manifestBytes)
    {
        Span<byte> origHash = stackalloc byte[32];
        Span<byte> manifestHash = stackalloc byte[32];

        HashFile(inputDllPath, origHash);
        SHA256.HashData(manifestBytes, manifestHash);
        return FormatCacheKey(origHash, manifestHash);
    }

    public static string GetCacheFilePath(string cacheDir, string cacheKey)
    {
        return Path.Combine(cacheDir, cacheKey + ".dll");
    }

    public static bool TryCopyFromCache(string cacheFilePath, string outputPath)
    {
        if (!File.Exists(cacheFilePath))
        {
            return false;
        }

        EnsureParentDirectory(outputPath);
        File.Copy(cacheFilePath, outputPath, overwrite: true);
        return true;
    }

    public static void WriteAtomically(string targetPath, byte[] bytes)
    {
        EnsureParentDirectory(targetPath);
        string dir = Path.GetDirectoryName(Path.GetFullPath(targetPath))!;
        string tmpPath = Path.Combine(dir, $".tmp_{Environment.ProcessId}_{Guid.NewGuid():N}.dll");
        try
        {
            File.WriteAllBytes(tmpPath, bytes);
            File.Move(tmpPath, targetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmpPath))
            {
                try { File.Delete(tmpPath); } catch { /* ignore cleanup error */ }
            }
        }
    }

    public static void EnsureParentDirectory(string filePath)
    {
        string? parent = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrWhiteSpace(parent) && !Directory.Exists(parent))
        {
            Directory.CreateDirectory(parent);
        }
    }

    private static void HashFile(string path, Span<byte> destination)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(HashBufferSize);
        try
        {
            using var fs = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                HashBufferSize,
                FileOptions.SequentialScan);
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            int bytesRead;
            while ((bytesRead = fs.Read(buffer, 0, buffer.Length)) > 0)
            {
                hasher.AppendData(buffer, 0, bytesRead);
            }

            hasher.GetHashAndReset(destination);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static string FormatCacheKey(ReadOnlySpan<byte> origHash, ReadOnlySpan<byte> manifestHash)
    {
        Span<char> chars = stackalloc char[129];
        WriteLowerHex(origHash, chars.Slice(0, 64));
        chars[64] = '_';
        WriteLowerHex(manifestHash, chars.Slice(65, 64));
        return new string(chars);
    }

    private static void WriteLowerHex(ReadOnlySpan<byte> bytes, Span<char> dest)
    {
        const string Hex = "0123456789abcdef";
        for (int i = 0; i < bytes.Length; i++)
        {
            byte b = bytes[i];
            dest[i * 2] = Hex[b >> 4];
            dest[i * 2 + 1] = Hex[b & 0x0F];
        }
    }
}
