using System;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;

namespace MarketSimulator;

/// <summary>
/// Workarounds for interop reads that come back wrong in this game.
///
/// Reading an Il2CppSystem.Nullable&lt;T&gt; field or return value through the generated interop boxes the
/// value as a T rather than as a Nullable, so HasValue and Value read the wrong bytes. A stall of 12 came back
/// as "has value, HELMET (0)"; a stall of 0 came back as "no value". Nullable values are read from raw memory instead.
/// </summary>
internal static class Interop
{
    /// <summary>Reads a Nullable&lt;T&gt; instance field straight from the object's memory. T must be a 1, 2, 4 or 8 byte value.</summary>
    internal static unsafe T? ReadNullableField<T>(Il2CppObjectBase obj, string fieldName) where T : unmanaged
    {
        if (obj == null) return null;
        IntPtr pointer = obj.Pointer;
        IntPtr field = FindField(IL2CPP.il2cpp_object_get_class(pointer), fieldName);
        if (field == IntPtr.Zero) throw new MissingFieldException(fieldName);

        byte* nullable = (byte*)pointer + IL2CPP.il2cpp_field_get_offset(field);
        // Layout: bool hasValue, then the value at its own alignment.
        if (nullable[0] == 0) return null;
        return *(T*)(nullable + sizeof(T));
    }

    private static IntPtr FindField(IntPtr klass, string name)
    {
        for (; klass != IntPtr.Zero; klass = IL2CPP.il2cpp_class_get_parent(klass))
        {
            IntPtr field = IL2CPP.GetIl2CppField(klass, name);
            if (field != IntPtr.Zero) return field;
        }
        return IntPtr.Zero;
    }
}
