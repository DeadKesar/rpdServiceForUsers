using System.IO.Compression;

namespace DisciplineDataExtractor;

/// <summary>Ограничения для пакетов Office, проверяемые до разбора XML.</summary>
public static class OfficeArchive
{
    public const int MaxEntries = 2048;
    public const long MaxExpandedBytes = 128L * 1024 * 1024;

    public static bool HasSignature(ReadOnlySpan<byte> file) => file.StartsWith("PK\x03\x04"u8);

    public static void Check(byte[] content)
    {
        if (!HasSignature(content))
            throw new InvalidDataException("У файла нет сигнатуры ZIP.");

        using var archive = new ZipArchive(new MemoryStream(content, writable: false), ZipArchiveMode.Read);
        if (archive.Entries.Count > MaxEntries)
            throw new InvalidDataException($"В архиве больше {MaxEntries} записей.");
        if (archive.Entries.Sum(entry => (decimal)entry.Length) > MaxExpandedBytes)
            throw ExpandedSizeExceeded();

        // Размеры в каталоге архива задаёт отправитель. Ограничиваем и фактически распакованные данные.
        Span<byte> buffer = stackalloc byte[8192];
        long expanded = 0;
        foreach (var entry in archive.Entries)
        {
            using var stream = entry.Open();
            long entryBytes = 0;
            int read;
            while ((read = stream.Read(buffer)) != 0)
            {
                expanded += read;
                entryBytes += read;
                if (expanded > MaxExpandedBytes) throw ExpandedSizeExceeded();
                if (entryBytes > entry.Length)
                    throw new InvalidDataException("Размер записи ZIP не совпадает с указанным в архиве.");
            }
            if (entryBytes != entry.Length)
                throw new InvalidDataException("Запись ZIP обрывается раньше указанного размера.");
        }
    }

    private static InvalidDataException ExpandedSizeExceeded() =>
        new($"Размер распакованного архива больше {MaxExpandedBytes / 1024 / 1024} МБ.");
}
