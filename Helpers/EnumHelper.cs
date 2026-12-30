using System;

namespace AmongUsPCMod
{
    // ============================================================================
    // THE FAC BITWISE ENUM TUNER: EXTENSION METHOD 
    // ============================================================================
    public static class EnumHelper
    {
        public static T[] GetAllValues<T>() where T : Enum
        {
            return Enum.GetValues(typeof(T)) as T[];
        }

        public static string[] GetAllNames<T>() where T : Enum
        {
            return Enum.GetNames(typeof(T));
        }

        /// <summary>
        ///  C# EXTENSION METHOD SIGNATURE REPAIR
        /// The 'this' modifier attaches these bitwise transformations directly to standard game types.
        /// </summary>
        public static T AddFlag<T>(this T value, T flag) where T : Enum
        {
            dynamic v = value;
            dynamic f = flag;
            return (T)(v | f);
        }

        public static T RemoveFlag<T>(this T value, T flag) where T : Enum
        {
            dynamic v = value;
            dynamic f = flag;
            return (T)(v & ~f);
        }

        public static T AddOrRemoveFlag<T>(this T value, T flag, bool addFlag) where T : Enum
        {
            return addFlag ? value.AddFlag(flag) : value.RemoveFlag(flag);
        }

        public static bool HasAnyFlag<T>(this T value, T flags) where T : Enum
        {
            var v = (int)(object)value;
            var f = (int)(object)flags;
            return (v & f) != 0;
        }
    }
}
