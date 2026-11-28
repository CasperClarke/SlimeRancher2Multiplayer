using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;

namespace SR2MP.Shared.Utils;

/// <summary>
/// Checks what a game object really is on the native side. Some game methods share their
/// compiled code with methods of other classes, so a patch on one also runs for the others, and
/// the managed wrapper it receives can claim a type the object does not have.
/// </summary>
internal static class NativeType
{
    internal static bool Is<T>(Il2CppObjectBase? obj) where T : Il2CppObjectBase
    {
        try
        {
            if (obj == null || obj.Pointer == IntPtr.Zero)
                return false;

            var wanted = Il2CppClassPointerStore<T>.NativeClassPtr;
            return wanted != IntPtr.Zero
                   && IL2CPP.il2cpp_class_is_assignable_from(wanted, IL2CPP.il2cpp_object_get_class(obj.Pointer));
        }
        catch
        {
            return false;
        }
    }
}
