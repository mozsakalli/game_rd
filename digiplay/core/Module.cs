using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
#if !DE_AOT
using System.Runtime.Loader;
#endif

namespace Digiplay;

// Remote Module giris sozlesmesi: izole AssetDatabase alir, Stage altina takilacak kok dugumu dondurur.
public interface IModuleEntry
{
    Node CreateRoot(AssetDatabase assets);
}

// Dinamik / Remote Modul (.pak): kendi asset'leri + kendi kodu (Dev: collectible ALC DLL, AOT: vmint .dmod).
// Moduldaki herhangi bir dugum/handler Faulted olursa (veya AOT'ta vmint_faulted) modul otomatik izole + Unload edilir;
// ana oyun etkilenmeden akmaya devam eder.
public sealed class RemoteModule
{
    public const string MetaKey = "__module/meta";
    public const string DllKey = "__module/code.dll";
    public const string DmodKey = "__module/code.dmod";

    public string Path { get; private set; }
    public string Name { get; private set; }
    public AssetDatabase Assets { get; private set; }
    public Node Root { get; private set; }
    public bool IsLoaded { get; private set; }
    public bool Faulted { get; private set; }
    public string Error { get; private set; }

    PakSource _pak;
    LocalizationTable _locTable;
#if !DE_AOT
    ModuleAlc _alc;
#else
    IntPtr _vm;
#endif

    static readonly List<RemoteModule> _all = new();
    public static IReadOnlyList<RemoteModule> All => _all;

    RemoteModule() { }

#if !DE_AOT
    sealed class ModuleAlc : AssemblyLoadContext
    {
        public ModuleAlc() : base(isCollectible: true) { }
        protected override Assembly Load(AssemblyName name) => null;
    }

    // Senkron yukleme (DevHost / testler icin: PakSource.OpenSync).
    public static RemoteModule Load(string pakPath, Node parent)
    {
        var m = new RemoteModule { Path = pakPath };
        _all.Add(m);
        try
        {
            m._pak = new PakSource(pakPath);
            if (m._pak == null)
                return m.Fail("pak acilamadi: " + pakPath);
            m.Assets = new AssetDatabase(m._pak);
            AssetCodec.Install(m.Assets);

            var meta = m._pak.ReadBytes(MetaKey);
            m.Name = meta != null ? Encoding.UTF8.GetString(meta).Split('\n')[0].Trim() : System.IO.Path.GetFileNameWithoutExtension(pakPath);

            var locBytes = m._pak.ReadBytes(LocaleCsv.DefaultPath);
            if (locBytes != null && locBytes.Length > 0)
            {
                m._locTable = LocaleCsv.Parse(Encoding.UTF8.GetString(locBytes));
                Localize.AddScope(m._locTable, highPriority: true);
            }

            var dll = m._pak.ReadBytes(DllKey);
            if (dll == null || dll.Length == 0)
                return m.Fail("pak icinde kod yok (" + DllKey + ")");

            if (!m.MountFromDll(dll, parent, out string err))
                return m.Fail(err);

            m.IsLoaded = true;
            Log.Info("module", $"Loaded remote module '{m.Name}' ({pakPath})");
            return m;
        }
        catch (Exception ex)
        {
            return m.Fail($"{ex.GetType().Name}: {ex.Message}");
        }
    }
#endif

    // Async yukleme (Release / Web / mobil): NativeFs async worker ile bloklamadan acar.
    public static async Task<RemoteModule> LoadAsync(string pakPath, Node parent)
    {
        var m = new RemoteModule { Path = pakPath };
        _all.Add(m);
        try
        {
            m._pak = await PakSource.OpenAsync(pakPath);
            if (m._pak == null)
                return m.Fail("pak acilamadi: " + pakPath);
            m.Assets = new AssetDatabase(m._pak);
            AssetCodec.Install(m.Assets);

            var meta = await m._pak.ReadBytesAsync(MetaKey);
            m.Name = meta != null ? Encoding.UTF8.GetString(meta).Split('\n')[0].Trim() : StemOf(pakPath);

            var locBytes = await m._pak.ReadBytesAsync(LocaleCsv.DefaultPath);
            if (locBytes != null && locBytes.Length > 0)
            {
                m._locTable = LocaleCsv.Parse(Encoding.UTF8.GetString(locBytes));
                Localize.AddScope(m._locTable, highPriority: true);
            }

#if !DE_AOT
            var dll = await m._pak.ReadBytesAsync(DllKey);
            if (dll == null || dll.Length == 0)
                return m.Fail("pak icinde kod yok (" + DllKey + ")");
            if (!m.MountFromDll(dll, parent, out string err))
                return m.Fail(err);
#else
            var dmod = await m._pak.ReadBytesAsync(DmodKey);
            if (dmod == null || dmod.Length == 0)
                return m.Fail("pak icinde vmint kodu yok (" + DmodKey + ")");
            if (!m.MountFromVmint(dmod, parent, out string err))
                return m.Fail(err);
#endif
            m.IsLoaded = true;
            Log.Info("module", $"Loaded remote module '{m.Name}' ({pakPath})");
            return m;
        }
        catch (Exception ex)
        {
            return m.Fail($"{ex.GetType().Name}: {ex.Message}");
        }
    }

#if !DE_AOT
    bool MountFromDll(byte[] dll, Node parent, out string err)
    {
        err = null;
        _alc = new ModuleAlc();
        using var ms = new MemoryStream(dll);
        var asm = _alc.LoadFromStream(ms);
        IModuleEntry entry = null;
        foreach (var t in asm.GetTypes())
        {
            if (!t.IsAbstract && typeof(IModuleEntry).IsAssignableFrom(t))
            {
                entry = (IModuleEntry)Activator.CreateInstance(t);
                break;
            }
        }
        if (entry == null)
        {
            err = "modulde IModuleEntry bulunamadi";
            return false;
        }
        Root = entry.CreateRoot(Assets);
        if (Root == null)
        {
            err = "IModuleEntry.CreateRoot null dondu";
            return false;
        }
        parent?.AddChild(Root);
        return true;
    }
#else
    [DllImport("__Internal", EntryPoint = "vmint_load")]
    static unsafe extern IntPtr VmintLoad(byte* data, int len, byte* name, byte* err, int errcap);
    [DllImport("__Internal", EntryPoint = "vmint_unload")]
    static extern void VmintUnload(IntPtr vm);
    [DllImport("__Internal", EntryPoint = "vmint_faulted")]
    static extern int VmintFaulted(IntPtr vm);
    [DllImport("__Internal", EntryPoint = "vmint_collect")]
    static extern int VmintCollect();
    [DllImport("__Internal", EntryPoint = "vmint_run_entry")]
    static extern int VmintRunEntry(IntPtr vm);

    unsafe bool MountFromVmint(byte[] dmod, Node parent, out string err)
    {
        err = null;
        byte[] nameBytes = Encoding.UTF8.GetBytes((Name ?? "module") + "\0");
        byte* errBuf = stackalloc byte[256];
        fixed (byte* pData = dmod, pName = nameBytes)
            _vm = VmintLoad(pData, dmod.Length, pName, errBuf, 256);
        if (_vm == IntPtr.Zero)
        {
            err = Marshal.PtrToStringAnsi((IntPtr)errBuf) ?? "vmint_load failed";
            return false;
        }
        VmintRunEntry(_vm);
        return true;
    }
#endif

    RemoteModule Fail(string why)
    {
        Error = why;
        Log.Error("module", why, Path);
        Unload();
        return this;
    }

    public void Unload()
    {
        _all.Remove(this);
        IsLoaded = false;
        if (Root != null && !Root._destroyed)
            Root.DestroyImmediate();
        Root = null;
        if (_locTable != null)
        {
            Localize.RemoveScope(_locTable);
            _locTable = null;
        }
        _pak = null;
        Assets = null;
#if !DE_AOT
        _alc?.Unload();
        _alc = null;
#else
        if (_vm != IntPtr.Zero) { VmintUnload(_vm); _vm = IntPtr.Zero; }
#endif
    }

    // Her frame Stage.Tick sonunda cagirilir: fault olmus modulu otomatik izole + Unload eder.
    public static void TickAll(float dt)
    {
        for (int i = _all.Count - 1; i >= 0; i--)
        {
            var m = _all[i];
            if (!m.IsLoaded) continue;
            m.Assets?.Tick(budget: 2, dt: dt);

            bool hasFault = HasAnyFault(m.Root);
#if DE_AOT
            if (m._vm != IntPtr.Zero && VmintFaulted(m._vm) != 0)
                hasFault = true;
#endif
            if (hasFault)
            {
                m.Faulted = true;
                m.Error = "Module faulted — automatically unloaded to protect host.";
                Log.Fault("module", $"Module '{m.Name}' faulted and was safely unloaded.", m.Path);
                m.Unload();
            }
        }
#if DE_AOT
        VmintCollect();
#endif
    }

    static string StemOf(string path)
    {
        if (string.IsNullOrEmpty(path)) return "module";
        int s = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
        string fn = s >= 0 ? path.Substring(s + 1) : path;
        int dot = fn.LastIndexOf('.');
        return dot > 0 ? fn.Substring(0, dot) : fn;
    }

    static bool HasAnyFault(Node n)
    {
        if (n == null || n._destroyed) return false;
        if (n.Faulted) return true;
        for (int i = 0; i < n.ChildCount; i++)
            if (HasAnyFault(n.ChildAt(i)))
                return true;
        return false;
    }
}
