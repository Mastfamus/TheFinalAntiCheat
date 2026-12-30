using System;
using Il2CppInterop.Runtime.InteropTypes;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC CODE TRANSLATOR: NATIVE C++ IL2CPP MEMORY BRIDGE 
    // ============================================================================
    public static class TheFACTranslator
    {
        /// <summary>
        /// Translates C# code --> native C++ code
        /// Prevents crashes
        /// </summary>
        public static bool TranslateObject<T>(this Il2CppObjectBase nativeObj, out T cSharpCasted) where T : Il2CppObjectBase
        {
            try {
                if (nativeObj == null) {
                    cSharpCasted = default;
                    return false;
                }
                cSharpCasted = nativeObj.TryCast<T>();
                return cSharpCasted != null;
            } catch {
                cSharpCasted = default;
                return false;
            }
        }
    }
}