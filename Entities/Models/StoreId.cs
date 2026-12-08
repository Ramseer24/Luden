using System.Buffers.Binary;

namespace Entities.Models;

public static class StoreId
{
    public const byte Account = 1;
    public const byte Game = 2;
    public const byte Order = 3;

    // Expose stable UUIDs without re-keying the existing database or its foreign keys.
    public static Guid From(ulong id, byte resource)
    {
        Span<byte> bytes = stackalloc byte[16];
        bytes.Clear();
        BinaryPrimitives.WriteUInt64BigEndian(bytes[8..], id);
        bytes[0] = 0x6c;
        bytes[1] = 0x75;
        bytes[2] = bytes[8];
        bytes[6] = 0x80;
        bytes[7] = resource;
        bytes[8] = 0x80;
        return new Guid(bytes, bigEndian: true);
    }

    public static ulong ToInternal(Guid id, byte resource)
    {
        Span<byte> bytes = stackalloc byte[16];
        id.TryWriteBytes(bytes, bigEndian: true, out _);
        bytes[8] = bytes[2];
        var value = BinaryPrimitives.ReadUInt64BigEndian(bytes[8..]);
        return From(value, resource) == id ? value : 0;
    }
}
