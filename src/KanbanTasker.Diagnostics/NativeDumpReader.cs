namespace KanbanTasker.Diagnostics;

/// <summary>Reads only the exception code/address and matching CodeView ID. Never exports dump memory or strings.</summary>
public static class NativeDumpReader
{
    public static CrashReport ReadSummary(string path, Guid sessionId, Guid reportId)
    {
        using var file = File.OpenRead(path);
        if (file.Length is < 32 or > 67108864) throw new InvalidDataException("Invalid dump size.");
        using var reader = new BinaryReader(file);
        if (reader.ReadUInt32() != 0x504d444d) throw new InvalidDataException("Invalid dump signature.");
        reader.ReadUInt32();
        var count = reader.ReadUInt32();
        var directory = reader.ReadUInt32();
        if (count > 64) throw new InvalidDataException("Too many dump streams.");
        uint exceptionRva = 0, modulesRva = 0;
        for (var i = 0; i < count; i++)
        {
            Seek(reader, directory + i * 12L, 12);
            var type = reader.ReadUInt32();
            var length = reader.ReadUInt32();
            var rva = reader.ReadUInt32();
            Seek(reader, rva, length);
            if (type == 6 && length >= 168) exceptionRva = rva;
            if (type == 4 && length >= 4) modulesRva = rva;
        }
        if (exceptionRva == 0) throw new InvalidDataException("No exception stream; not a confirmed fault.");
        Seek(reader, exceptionRva + 8L, 24);
        var code = reader.ReadUInt32();
        reader.ReadUInt32(); reader.ReadUInt64();
        var address = reader.ReadUInt64();
        // Manual snapshots use a synthetic exception. Only deliberate real faults are accepted in this prototype.
        if (code is not (0xc0000005 or 0xc00000fd or 0xc0000409 or 0xe0434352 or 0xc000001d))
            throw new InvalidDataException("Unsupported exception evidence.");
        Guid? moduleId = null;
        ulong? moduleOffset = null;
        if (modulesRva != 0)
        {
            Seek(reader, modulesRva, 4);
            var modules = reader.ReadUInt32();
            if (modules > 4096) throw new InvalidDataException("Too many modules.");
            for (var i = 0; i < modules; i++)
            {
                var entry = modulesRva + 4L + i * 108L;
                Seek(reader, entry, 108);
                var imageBase = reader.ReadUInt64();
                var size = reader.ReadUInt32();
                if (address < imageBase || address - imageBase >= size) continue;
                moduleOffset = address - imageBase;
                Seek(reader, entry + 76, 8);
                var cvSize = reader.ReadUInt32();
                var cvRva = reader.ReadUInt32();
                if (cvSize >= 24)
                {
                    Seek(reader, cvRva, cvSize);
                    if (reader.ReadUInt32() == 0x53445352) moduleId = new Guid(reader.ReadBytes(16));
                }
                break;
            }
        }
        return new(reportId, sessionId, File.GetLastWriteTimeUtc(path), CaptureBackend.Crashpad,
            "2.0.4.0", Environment.Version.ToString(), Environment.OSVersion.Version.ToString(),
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(), code,
            "NativeException", [], moduleId, moduleOffset);
    }

    private static void Seek(BinaryReader reader, long offset, long length)
    {
        if (offset < 0 || length < 0 || offset > reader.BaseStream.Length - length)
            throw new InvalidDataException("Dump stream exceeds file bounds.");
        reader.BaseStream.Position = offset;
    }
}
