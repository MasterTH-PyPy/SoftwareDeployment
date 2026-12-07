namespace SoftwareDeployment.Server.Services;

/// <summary>
/// Extracts the embedded application icon from a Windows PE file (.exe/.dll) by
/// parsing its resource section directly — no System.Drawing and no Windows-only
/// APIs, so it runs wherever the server runs. Returns a complete multi-size .ico
/// (all images of the first icon group), or null if the file has no icon or is
/// not a parseable PE. The raw RT_ICON payloads are copied verbatim, so both
/// classic DIB and modern PNG-compressed (256×256) icon images survive.
/// </summary>
public static class ExeIconExtractor
{
    private const int RT_ICON = 3;
    private const int RT_GROUP_ICON = 14;

    /// <summary>Builds an .ico from the first icon group in the PE, or null on failure.</summary>
    public static byte[]? ExtractIco(Stream pe)
    {
        try
        {
            if (!pe.CanSeek) return null;
            var r = new BinaryReader(pe);

            // DOS header: 'MZ', e_lfanew (PE header offset) at 0x3C.
            pe.Seek(0, SeekOrigin.Begin);
            if (r.ReadUInt16() != 0x5A4D) return null;
            pe.Seek(0x3C, SeekOrigin.Begin);
            uint peOffset = r.ReadUInt32();

            pe.Seek(peOffset, SeekOrigin.Begin);
            if (r.ReadUInt32() != 0x0000_4550) return null; // 'PE\0\0'

            // COFF header.
            r.ReadUInt16();                            // Machine
            ushort numberOfSections = r.ReadUInt16();
            r.ReadUInt32();                            // TimeDateStamp
            r.ReadUInt32();                            // PointerToSymbolTable
            r.ReadUInt32();                            // NumberOfSymbols
            ushort sizeOfOptionalHeader = r.ReadUInt16();
            r.ReadUInt16();                            // Characteristics

            long sectionTable = peOffset + 24 + sizeOfOptionalHeader;

            // Locate the .rsrc section for RVA↔file-offset mapping.
            long rsrcVa = 0, rsrcPtr = 0, rsrcSize = 0;
            pe.Seek(sectionTable, SeekOrigin.Begin);
            for (int i = 0; i < numberOfSections; i++)
            {
                string name = System.Text.Encoding.ASCII.GetString(r.ReadBytes(8)).TrimEnd('\0');
                r.ReadUInt32();                        // VirtualSize
                uint virtualAddress = r.ReadUInt32();
                uint sizeOfRawData = r.ReadUInt32();
                uint pointerToRawData = r.ReadUInt32();
                r.ReadUInt32(); r.ReadUInt32();        // reloc / line-number pointers
                r.ReadUInt16(); r.ReadUInt16();        // counts
                r.ReadUInt32();                        // Characteristics
                if (name == ".rsrc")
                {
                    rsrcVa = virtualAddress;
                    rsrcPtr = pointerToRawData;
                    rsrcSize = sizeOfRawData;
                }
            }
            if (rsrcPtr == 0) return null;             // no resource section

            // Directory-entry offsets are relative to the resource section start;
            // a resource DATA_ENTRY's OffsetToData is an image RVA (different base).
            long SectionOffset(uint sectionRelative) => rsrcPtr + sectionRelative;
            long RvaToFile(uint rva) => rsrcPtr + (rva - rsrcVa);

            // Finds the id entry in a directory; out child is a file offset, isDir says
            // whether it points to a subdirectory (vs a leaf data entry).
            bool FindId(long dirOffset, int wantId, out long child, out bool isDir)
            {
                child = -1; isDir = false;
                pe.Seek(dirOffset + 12, SeekOrigin.Begin);
                int count = r.ReadUInt16() + r.ReadUInt16();   // named + id entries
                long entries = dirOffset + 16;
                for (int i = 0; i < count; i++)
                {
                    pe.Seek(entries + i * 8, SeekOrigin.Begin);
                    uint nameOrId = r.ReadUInt32();
                    uint offset = r.ReadUInt32();
                    if ((nameOrId & 0x8000_0000) != 0) continue;   // skip named entries
                    if ((int)nameOrId != wantId) continue;
                    isDir = (offset & 0x8000_0000) != 0;
                    child = SectionOffset(offset & 0x7FFF_FFFF);
                    return true;
                }
                return false;
            }

            // First entry of a directory (used for the name/id and language levels).
            bool FirstChild(long dirOffset, out long child, out bool isDir)
            {
                child = -1; isDir = false;
                pe.Seek(dirOffset + 12, SeekOrigin.Begin);
                int count = r.ReadUInt16() + r.ReadUInt16();
                if (count == 0) return false;
                pe.Seek(dirOffset + 16, SeekOrigin.Begin);
                r.ReadUInt32();                                // name/id
                uint offset = r.ReadUInt32();
                isDir = (offset & 0x8000_0000) != 0;
                child = SectionOffset(offset & 0x7FFF_FFFF);
                return true;
            }

            // Resolve type → (id|first) → first language → leaf, returning (fileOffset, size).
            (long off, int size)? Leaf(int typeId, int? wantId)
            {
                if (!FindId(rsrcPtr, typeId, out long typeDir, out bool td) || !td) return null;

                long nameDir;
                if (wantId is int id)
                {
                    if (!FindId(typeDir, id, out nameDir, out bool nd) || !nd) return null;
                }
                else if (!FirstChild(typeDir, out nameDir, out bool nd2) || !nd2) return null;

                if (!FirstChild(nameDir, out long leaf, out _)) return null;

                pe.Seek(leaf, SeekOrigin.Begin);
                uint offToData = r.ReadUInt32();
                uint size = r.ReadUInt32();
                long fileOff = RvaToFile(offToData);
                if (fileOff < rsrcPtr || fileOff >= rsrcPtr + rsrcSize) return null;
                if (size == 0 || size > 16 * 1024 * 1024) return null;
                return (fileOff, (int)size);
            }

            // First icon group (GRPICONDIR).
            var group = Leaf(RT_GROUP_ICON, null);
            if (group is null) return null;
            pe.Seek(group.Value.off, SeekOrigin.Begin);
            byte[] grp = r.ReadBytes(group.Value.size);
            if (grp.Length < 6) return null;

            ushort idCount = BitConverter.ToUInt16(grp, 4);
            if (idCount == 0 || idCount > 64 || grp.Length < 6 + idCount * 14) return null;

            var images = new List<(byte[] dir12, byte[] data)>();
            for (int i = 0; i < idCount; i++)
            {
                int b = 6 + i * 14;
                byte[] dir12 = new byte[12];
                Array.Copy(grp, b, dir12, 0, 12);                 // bWidth..dwBytesInRes
                ushort nId = BitConverter.ToUInt16(grp, b + 12);  // RT_ICON resource id

                var icon = Leaf(RT_ICON, nId);
                if (icon is null) continue;
                pe.Seek(icon.Value.off, SeekOrigin.Begin);
                images.Add((dir12, r.ReadBytes(icon.Value.size)));
            }
            if (images.Count == 0) return null;

            return BuildIco(images);
        }
        catch
        {
            return null;
        }
    }

    private static byte[] BuildIco(List<(byte[] dir12, byte[] data)> images)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);

        w.Write((ushort)0);                 // idReserved
        w.Write((ushort)1);                 // idType = icon
        w.Write((ushort)images.Count);      // idCount

        int offset = 6 + images.Count * 16; // image data starts after the directory
        foreach (var (dir12, data) in images)
        {
            // dir12: bWidth,bHeight,bColorCount,bReserved (4) + wPlanes(2) + wBitCount(2) + dwBytesInRes(4)
            w.Write(dir12, 0, 8);           // first 8 bytes carry over unchanged
            w.Write((uint)data.Length);     // dwBytesInRes (authoritative size of the image)
            w.Write((uint)offset);          // dwImageOffset
            offset += data.Length;
        }
        foreach (var (_, data) in images)
            w.Write(data);

        w.Flush();
        return ms.ToArray();
    }
}
