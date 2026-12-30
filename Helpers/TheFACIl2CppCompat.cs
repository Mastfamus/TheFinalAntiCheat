#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace AmongUsPCMod
{
    // ============================================================================
    //  THE FAC IL2CPP COMPATIBILITY LAYER (v1.0.0)
    //
    //  WHY THIS FILE EXISTS
    //  LogOutput.log shows the mod was compiled against UnityEngine reference DLLs whose signatures differ from the IL2CPP interop
    //  DLLs the game actually loads at runtime. Four member references were missing at runtime:
    //     MonoBehaviour.StartCoroutine(System.Collections.IEnumerator)
    //     Component.GetComponentsInChildren<T>(bool)            (returns T[] there, Il2CppArrayBase<T> at runtime)
    //     UnityAction..ctor(object, IntPtr)                      (a plain delegate there, an Il2Cpp class at runtime)
    //     ImageConversion.LoadImage(Texture2D, byte[])           (Il2CppStructArray<byte> at runtime)
    //  A missing member does not just fail that one call: the JIT refuses the WHOLE method that contains it, so an inner
    //  try/catch cannot help. Every method with such a call was dead (tracker, menu, friends panel, admin tags, HUD postfix chain...).
    //
    //  Every helper here resolves the real runtime member by REFLECTION, so this file compiles and works with either reference
    //  set (stub Unity DLLs or the real BepInEx/interop DLLs). Rule for the rest of the mod: do not call the four members above
    //  directly, go through FACIl2Cpp.
    //
    //  Nothing in this file touches the network.
    // ============================================================================
    internal static class FACIl2Cpp
    {
        private const BindingFlags PublicStatic = BindingFlags.Public | BindingFlags.Static;
        private const BindingFlags PublicInstance = BindingFlags.Public | BindingFlags.Instance;

        private static readonly HashSet<string> warned = new HashSet<string>();

        private static void WarnOnce(string key, string message)
        {
            lock (warned)
            {
                if (!warned.Add(key)) return;
            }
            System.Console.WriteLine("[The FAC Compat]: " + message);
        }
         private static IntPtr cachedIl2CppDomain = IntPtr.Zero;

	/// <summary>Attaches the current managed thread (and finalizer/pool workers) to the IL2CPP domain so Android GC sweeps don't SIGSEGV.</summary>
	internal static void EnsureIl2CppThreadAttached()
	{
  	  try
   	      {
        	   if (cachedIl2CppDomain == IntPtr.Zero)
          	    cachedIl2CppDomain = IL2CPP.il2cpp_domain_get();

     			   if (cachedIl2CppDomain != IntPtr.Zero)
          		  IL2CPP.il2cpp_thread_attach(cachedIl2CppDomain);
    	               }
  	    catch { }
	}
        internal static Sprite? CreateSprite(Texture2D? texture, float pixelsPerUnit = 100f)
	{
    		if (texture == null) return null;
   	   try
    		{
        Rect rect = new Rect(0f, 0f, texture.width, texture.height);
        Vector2 pivot = new Vector2(0.5f, 0.5f);
        Sprite sprite = Sprite.Create(texture, rect, pivot, pixelsPerUnit, 0u, SpriteMeshType.FullRect, Vector4.zero, false);
        sprite.hideFlags = HideFlags.HideAndDontSave;
        return sprite;
            }
             catch (Exception ex)
             {
        	WarnOnce("createsprite", "Sprite.Create failed: " + ex.Message);
       		 return null;
    	    }
	}

        // ------------------------------------------------------------------------------------------------
        //  Coroutines
        // ------------------------------------------------------------------------------------------------
        private static MethodInfo? startCoroutineExtension;
        private static bool startCoroutineResolved;

        private static MethodInfo? ResolveStartCoroutine()
        {
            if (startCoroutineResolved) return startCoroutineExtension;
            startCoroutineResolved = true;

            try
            {
                foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    string? asmName = asm.GetName().Name;
                    if (asmName == null || !asmName.StartsWith("BepInEx.Unity.IL2CPP", StringComparison.Ordinal)) continue;

                    Type? holder = asm.GetType("BepInEx.Unity.IL2CPP.Utils.MonoBehaviourExtensions", false);
                    if (holder == null) continue;

                    foreach (MethodInfo m in holder.GetMethods(PublicStatic))
                    {
                        if (m.Name != "StartCoroutine") continue;
                        ParameterInfo[] ps = m.GetParameters();
                        if (ps.Length == 2 && ps[1].ParameterType == typeof(IEnumerator))
                        {
                            startCoroutineExtension = m;
                            return m;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[The FAC Compat]: StartCoroutine lookup failed: " + ex.Message);
            }

            WarnOnce("startco", "BepInEx.Unity.IL2CPP.Utils.MonoBehaviourExtensions.StartCoroutine was not found; coroutines cannot start.");
            return null;
        }

        /// <summary>Starts a managed IEnumerator on a game MonoBehaviour (BepInEx wraps it for IL2CPP). Never throws.</summary>
        internal static bool Run(MonoBehaviour? host, IEnumerator? routine)
        {
            if (host == null || routine == null) return false;

            try
            {
                MethodInfo? method = ResolveStartCoroutine();
                if (method == null) return false;
                method.Invoke(null, new object[] { host, routine });
                return true;
            }
            catch (Exception ex)
            {
                Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                WarnOnce("startco-run-" + inner.GetType().Name, "StartCoroutine failed: " + inner.Message);
                return false;
            }
        }

        // ------------------------------------------------------------------------------------------------
        //  Textures and audio data (byte[] / float[] -> Il2CppStructArray)
        // ------------------------------------------------------------------------------------------------
        private static MethodInfo? loadImageMethod;
        private static bool loadImageNeedsIl2CppArray;
        private static bool loadImageResolved;

        internal static bool LoadImage(Texture2D? texture, byte[]? data)
        {
            if (texture == null || data == null || data.Length == 0) return false;

            try
            {
                if (!loadImageResolved)
                {
                    loadImageResolved = true;
                    Type? conversion = AccessTools.TypeByName("UnityEngine.ImageConversion");
                    if (conversion != null)
                    {
                        foreach (MethodInfo m in conversion.GetMethods(PublicStatic))
                        {
                            if (m.Name != "LoadImage") continue;
                            ParameterInfo[] ps = m.GetParameters();
                            if (ps.Length != 2 || ps[0].ParameterType.Name != "Texture2D") continue;

                            loadImageMethod = m;
                            loadImageNeedsIl2CppArray = ps[1].ParameterType != typeof(byte[]);
                            break;
                        }
                    }

                    if (loadImageMethod == null) WarnOnce("loadimage", "UnityEngine.ImageConversion.LoadImage was not found; custom images cannot load.");
                }

                if (loadImageMethod == null) return false;

                object argument = loadImageNeedsIl2CppArray ? (object)(Il2CppStructArray<byte>)data : data;
                object? result = loadImageMethod.Invoke(null, new object[] { texture, argument });
                return result is bool ok && ok;
            }
            catch (Exception ex)
            {
                Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                WarnOnce("loadimage-run", "LoadImage failed: " + inner.Message);
                return false;
            }
        }

        private static MethodInfo? setDataMethod;
        private static bool setDataNeedsIl2CppArray;
        private static bool setDataResolved;

        internal static bool SetClipData(AudioClip? clip, float[]? data, int offsetSamples)
        {
            if (clip == null || data == null) return false;

            try
            {
                if (!setDataResolved)
                {
                    setDataResolved = true;
                    foreach (MethodInfo m in typeof(AudioClip).GetMethods(PublicInstance))
                    {
                        if (m.Name != "SetData") continue;
                        ParameterInfo[] ps = m.GetParameters();
                        if (ps.Length != 2 || ps[1].ParameterType != typeof(int)) continue;

                        setDataMethod = m;
                        setDataNeedsIl2CppArray = ps[0].ParameterType != typeof(float[]);
                        break;
                    }

                    if (setDataMethod == null) WarnOnce("setdata", "AudioClip.SetData was not found; raw audio cannot be uploaded.");
                }

                if (setDataMethod == null) return false;

                object argument = setDataNeedsIl2CppArray ? (object)(Il2CppStructArray<float>)data : data;
                setDataMethod.Invoke(clip, new object[] { argument, offsetSamples });
                return true;
            }
            catch (Exception ex)
            {
                Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                WarnOnce("setdata-run", "AudioClip.SetData failed: " + inner.Message);
                return false;
            }
        }

        // ------------------------------------------------------------------------------------------------
        //  UnityAction / button listeners
        // ------------------------------------------------------------------------------------------------
        internal static UnityEngine.Events.UnityAction? ToUnityAction(Action? action)
        {
            if (action == null) return null;

            Type actionType = typeof(UnityEngine.Events.UnityAction);
            object? converted = null;

            // 1) Il2CppInterop's own managed -> IL2CPP delegate bridge
            try
            {
                MethodInfo? bridge = typeof(DelegateSupport).GetMethods(PublicStatic)
                    .FirstOrDefault(m => m.Name == "ConvertDelegate" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1);
                if (bridge != null) converted = bridge.MakeGenericMethod(actionType).Invoke(null, new object[] { action });
            }
            catch { converted = null; }

            // 2) the implicit Action -> UnityAction operator that interop generates
            if (converted == null)
            {
                try
                {
                    MethodInfo? op = actionType.GetMethod("op_Implicit", PublicStatic, null, new[] { typeof(Action) }, null);
                    if (op != null) converted = op.Invoke(null, new object[] { action });
                }
                catch { converted = null; }
            }

            // 3) a regular .NET delegate type (stub reference sets)
            if (converted == null && typeof(Delegate).IsAssignableFrom(actionType))
            {
                try { converted = Delegate.CreateDelegate(actionType, action.Target, action.Method); }
                catch { converted = null; }
            }

            if (converted == null)
            {
                WarnOnce("unityaction", "Could not convert a managed Action to UnityAction; a button listener was skipped.");
                return null;
            }

            return converted as UnityEngine.Events.UnityAction;
        }

        /// <summary>Replaces the click handlers of a PassiveButton with one managed action.</summary>
        internal static bool SetClick(PassiveButton? button, Action onClick)
        {
            if (button == null) return false;

            try
            {
                UnityEngine.Events.UnityAction? listener = ToUnityAction(onClick);
                if (listener == null) return false;

                button.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
                button.OnClick.AddListener(listener);
                return true;
            }
            catch (Exception ex)
            {
                WarnOnce("setclick", "SetClick failed: " + ex.Message);
                return false;
            }
        }

        /// <summary>Adds one managed action to any UnityEvent (OnMouseOver / OnMouseOut ...).</summary>
        internal static bool AddListener(UnityEngine.Events.UnityEvent? unityEvent, Action action)
        {
            if (unityEvent == null) return false;

            try
            {
                UnityEngine.Events.UnityAction? listener = ToUnityAction(action);
                if (listener == null) return false;
                unityEvent.AddListener(listener);
                return true;
            }
            catch (Exception ex)
            {
                WarnOnce("addlistener", "AddListener failed: " + ex.Message);
                return false;
            }
        }

        // ------------------------------------------------------------------------------------------------
        //  Array-returning generic Unity calls
        // ------------------------------------------------------------------------------------------------
        private static readonly Dictionary<string, MethodInfo?> genericCache = new Dictionary<string, MethodInfo?>();

        private static MethodInfo? FindGeneric(Type owner, string name, BindingFlags flags, Type? onlyParameter)
        {
            string key = owner.FullName + "|" + name + "|" + (onlyParameter?.Name ?? "-");
            lock (genericCache)
            {
                if (genericCache.TryGetValue(key, out MethodInfo? cached)) return cached;
            }

            MethodInfo? found = null;
            try
            {
                foreach (MethodInfo m in owner.GetMethods(flags))
                {
                    if (m.Name != name || !m.IsGenericMethodDefinition || m.GetGenericArguments().Length != 1) continue;
                    ParameterInfo[] ps = m.GetParameters();
                    if (onlyParameter == null ? ps.Length == 0 : (ps.Length == 1 && ps[0].ParameterType == onlyParameter))
                    {
                        found = m;
                        break;
                    }
                }
            }
            catch { found = null; }

            lock (genericCache) { genericCache[key] = found; }
            return found;
        }

        private static List<T> Collect<T>(object? result) where T : class
        {
            var list = new List<T>();
            if (result is IEnumerable sequence)
            {
                foreach (object? item in sequence)
                {
                    if (item is T typed) list.Add(typed);
                }
            }
            return list;
        }

        /// <summary>Component.GetComponentsInChildren&lt;T&gt;(includeInactive) as a plain List.</summary>
        internal static List<T> GetChildren<T>(Component? root, bool includeInactive = true) where T : class
        {
            if (root == null) return new List<T>();

            try
            {
                MethodInfo? method = FindGeneric(typeof(Component), "GetComponentsInChildren", PublicInstance, typeof(bool));
                if (method == null) return new List<T>();
                return Collect<T>(method.MakeGenericMethod(typeof(T)).Invoke(root, new object[] { includeInactive }));
            }
            catch (Exception ex)
            {
                WarnOnce("children-" + typeof(T).Name, "GetComponentsInChildren<" + typeof(T).Name + "> failed: " + ex.Message);
                return new List<T>();
            }
        }

        internal static List<T> GetChildren<T>(GameObject? root, bool includeInactive = true) where T : class
        {
            return root == null ? new List<T>() : GetChildren<T>(root.transform, includeInactive);
        }

        /// <summary>Resources.FindObjectsOfTypeAll&lt;T&gt;() as a plain List.</summary>
        internal static List<T> FindAllLoaded<T>() where T : class
        {
            try
            {
                MethodInfo? method = FindGeneric(typeof(Resources), "FindObjectsOfTypeAll", PublicStatic, null);
                if (method == null) return new List<T>();
                return Collect<T>(method.MakeGenericMethod(typeof(T)).Invoke(null, Array.Empty<object>()));
            }
            catch (Exception ex)
            {
                WarnOnce("findall-" + typeof(T).Name, "FindObjectsOfTypeAll<" + typeof(T).Name + "> failed: " + ex.Message);
                return new List<T>();
            }
        }

        /// <summary>LayerMask.GetMask(params string[]) without the string[] / Il2CppStringArray signature problem.</summary>
        internal static int GetLayerMask(params string[] layerNames)
        {
            int mask = 0;
            foreach (string layerName in layerNames)
            {
                int layer = LayerMask.NameToLayer(layerName);
                if (layer >= 0) mask |= 1 << layer;
            }
            return mask;
        }

        /// <summary>Longest clip (seconds) in an Animator's controller, or 0 when it can't be read.</summary>
        internal static float LongestClipLength(Animator? animator)
        {
            float longest = 0f;
            try
            {
                if (animator == null) return 0f;
                RuntimeAnimatorController? controller = animator.runtimeAnimatorController;
                if (controller == null) return 0f;

                PropertyInfo? clipsProperty = typeof(RuntimeAnimatorController).GetProperty("animationClips", PublicInstance);
                if (clipsProperty == null) return 0f;

                if (clipsProperty.GetValue(controller, null) is IEnumerable clips)
                {
                    foreach (object? entry in clips)
                    {
                        if (entry is AnimationClip clip && clip.length > longest) longest = clip.length;
                    }
                }
            }
            catch { }
            return longest;
        }

        // ------------------------------------------------------------------------------------------------
        //  UnityWebRequest helpers
        //  LogOutput.log: UnityWebRequestTexture.GetTexture dies inside the interop DLL (DownloadHandlerTexture..ctor(Boolean) is missing)
        //  and `using (UnityWebRequest ...)` throws EntryPointNotFoundException from IDisposable.Dispose(). So images are downloaded as
        //  plain bytes (UnityWebRequest.Get, which is proven to work) and the request is released through SafeDispose.
        // ------------------------------------------------------------------------------------------------
        /// <summary>The downloaded body as byte[] (DownloadHandler.data is byte[] in the stub DLLs, Il2CppStructArray&lt;byte&gt; at runtime).</summary>
                    private static PropertyInfo? downloadDataProp;
        private static MethodInfo? downloadGetDataMethod;
        private static bool downloadDataResolved;

        /// <summary>The downloaded body as byte[] (DownloadHandler.data is byte[] in the stub DLLs, Il2CppStructArray&lt;byte&gt; at runtime).</summary>
        internal static byte[]? GetDownloadedBytes(UnityEngine.Networking.UnityWebRequest? request)
        {
            if (request == null) return null;

            try
            {
                var handler = request.downloadHandler;
                if (handler == null) return null;

                if (!downloadDataResolved)
                {
                    downloadDataResolved = true;
                    Type baseType = typeof(UnityEngine.Networking.DownloadHandler);
                    downloadDataProp = baseType.GetProperty("data", PublicInstance);
                    downloadGetDataMethod = baseType.GetMethod("GetData", PublicInstance, null, Type.EmptyTypes, null);
                }

                object? value = null;
                if (downloadDataProp != null)
                {
                    value = downloadDataProp.GetValue(handler, null);
                }
                else if (downloadGetDataMethod != null)
                {
                    value = downloadGetDataMethod.Invoke(handler, null);
                }

                if (value == null) return null;

                // Copy immediately into a managed byte[] so IL2CPP GC cannot collect the backing buffer
                if (value is byte[] plain)
                {
                    byte[] copy = new byte[plain.Length];
                    Buffer.BlockCopy(plain, 0, copy, 0, plain.Length);
                    return copy;
                }

                if (value is Il2CppStructArray<byte> il2cppBytes)
                {
                    int len = il2cppBytes.Length;
                    byte[] copy = new byte[len];
                    for (int i = 0; i < len; i++) copy[i] = il2cppBytes[i];
                    return copy;
                }

                if (value is IEnumerable<byte> sequence)
                {
                    return sequence.ToArray();
                }

                // Keep references alive until copy finishes
                GC.KeepAlive(handler);
                GC.KeepAlive(request);
            }
            catch (Exception ex)
            {
                Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                WarnOnce("getbytes", "Could not read the downloaded bytes: " + inner.GetType().Name + ": " + inner.Message);
            }
            return null;
        }

        /// <summary>Calls Dispose() by reflection and never throws (the IDisposable interface call is what fails on IL2CPP objects).</summary>
        internal static void SafeDispose(object? disposable)
        {
            if (disposable == null) return;
            try { disposable.GetType().GetMethod("Dispose", PublicInstance, null, Type.EmptyTypes, null)?.Invoke(disposable, null); }
            catch { }
        }

        // ------------------------------------------------------------------------------------------------
        //  HudManager access
        //  HudManager is a DestroyableSingleton: reading HudManager.Instance when none exists CREATES an empty one. In the main menu that
        //  empty HudManager threw a NullReferenceException from Start() and from Update() on every frame (1000+ times in LogOutput.log).
        //  Everything that may run outside a lobby / match goes through this instead.
        // ------------------------------------------------------------------------------------------------
        internal static HudManager? TryGetHud()
        {
            try { return HudManager.InstanceExists ? HudManager.Instance : null; }
            catch { return null; }
        }

        // ------------------------------------------------------------------------------------------------
        //  Il2Cpp casts
        //  The UnityEngine reference DLLs this project is compiled against are stubs: a game type that derives from MonoBehaviour
        //  (PlayerTask, Console, ...) does NOT derive from Il2CppObjectBase at compile time, so  task.TryCast<NormalPlayerTask>()  and
        //  the IL2CPPHelper / TheFACTranslator extensions (they need an Il2CppObjectBase receiver) give CS1929. At RUNTIME the real interop
        //  object does have Il2CppObjectBase.TryCast<T>(), so it is called by reflection, like every other member in this file.
        // ------------------------------------------------------------------------------------------------
        private static readonly Dictionary<Type, MethodInfo?> tryCastMethods = new Dictionary<Type, MethodInfo?>();

        /// <summary>
        /// The real Il2Cpp cast: returns <paramref name="source"/> as a <typeparamref name="T"/> when the NATIVE object is one (a PlayerTask that
        /// really is a NormalPlayerTask ...), otherwise null. A plain C# "as" cannot do this because the interop wrapper keeps the declared type.
        /// Never throws.
        /// </summary>
        internal static T? TryCastTo<T>(object? source) where T : class
        {
            if (source == null) return null;
            if (source is T direct) return direct; // the wrapper already has the wanted managed type

            try
            {
                Type sourceType = source.GetType();
                MethodInfo? open;
                lock (tryCastMethods)
                {
                    if (!tryCastMethods.TryGetValue(sourceType, out open))
                    {
                        open = null;
                        foreach (MethodInfo m in sourceType.GetMethods(PublicInstance))
                        {
                            if (m.Name == "TryCast" && m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 1 && m.GetParameters().Length == 0)
                            {
                                open = m;
                                break;
                            }
                        }
                        tryCastMethods[sourceType] = open;
                    }
                }

                if (open == null)
                {
                    WarnOnce("trycast-missing-" + sourceType.Name, sourceType.Name + " has no TryCast<T>(): the Il2Cpp cast to " + typeof(T).Name + " is not possible.");
                    return null;
                }

                return open.MakeGenericMethod(typeof(T)).Invoke(source, null) as T;
            }
            catch (Exception ex)
            {
                Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                WarnOnce("trycast-run-" + typeof(T).Name, "TryCast<" + typeof(T).Name + "> failed: " + inner.Message);
                return null;
            }
        }

        // ------------------------------------------------------------------------------------------------
        //  Misc helpers
        // ------------------------------------------------------------------------------------------------
        /// <summary>Sets a static property on a type found by name (used for the telemetry switches, whose modules may not be referenced).</summary>
        internal static bool TrySetStatic(string typeName, string memberName, object value)
        {
            try
            {
                Type? type = AccessTools.TypeByName(typeName);
                if (type == null) return false;

                PropertyInfo? property = type.GetProperty(memberName, PublicStatic);
                if (property != null && property.CanWrite)
                {
                    property.SetValue(null, value, null);
                    return true;
                }

                FieldInfo? field = type.GetField(memberName, PublicStatic);
                if (field != null)
                {
                    field.SetValue(null, value);
                    return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>Hooks SceneManager.sceneLoaded through the Il2CppInterop delegate bridge. False when the hook could not be installed.</summary>
        internal static bool HookSceneLoaded(Action<string> onSceneLoaded)
        {
            try
            {
                Type? sceneManager = AccessTools.TypeByName("UnityEngine.SceneManagement.SceneManager");
                MethodInfo? add = sceneManager?.GetMethod("add_sceneLoaded", PublicStatic);
                if (add == null) return false;

                Type delegateType = add.GetParameters()[0].ParameterType;
                Action<UnityEngine.SceneManagement.Scene, UnityEngine.SceneManagement.LoadSceneMode> managed = (scene, mode) =>
                {
                    try { onSceneLoaded(scene.name); } catch { }
                };

                MethodInfo? bridge = typeof(DelegateSupport).GetMethods(PublicStatic)
                    .FirstOrDefault(m => m.Name == "ConvertDelegate" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1);
                if (bridge == null) return false;

                object? il2cppDelegate = bridge.MakeGenericMethod(delegateType).Invoke(null, new object[] { managed });
                if (il2cppDelegate == null) return false;

                add.Invoke(null, new[] { il2cppDelegate });
                return true;
            }
            catch (Exception ex)
            {
                WarnOnce("scenehook", "sceneLoaded hook failed: " + ex.Message);
                return false;
            }
        }
    }
}
