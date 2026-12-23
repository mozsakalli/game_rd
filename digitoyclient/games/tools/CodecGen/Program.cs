using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using M;

namespace CodecGen;

// Digitoy.Common.dll icindeki M.ICodecModel siniflarini, enum'lari ve const tablolarini
// okuyup TypeScript tip tanimlari (models.g.ts) + bayt-bayt uyumlu binary codec (codec.g.ts) uretir.
static class Program
{
    static int Main(string[] args)
    {
        string? outDir = null;
        string? dllPath = null;
        string? vectorsPath = null;

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--out" && i + 1 < args.Length) outDir = Path.GetFullPath(args[++i]);
            else if (args[i] == "--dll" && i + 1 < args.Length) dllPath = Path.GetFullPath(args[++i]);
            else if (args[i] == "--emit-vectors" && i + 1 < args.Length) vectorsPath = Path.GetFullPath(args[++i]);
        }

        if (string.IsNullOrEmpty(outDir))
        {
            Console.Error.WriteLine("Usage: CodecGen --out <dir> [--dll <Digitoy.Common.dll>] [--emit-vectors <file>]");
            return 1;
        }

        Assembly asm = dllPath != null ? Assembly.LoadFrom(dllPath) : typeof(Codec).Assembly;
        Directory.CreateDirectory(outDir);

        var allTypes = GetLoadableTypes(asm)
            .OrderBy(t => FullName(t), StringComparer.Ordinal)
            .ToList();

        var enums = allTypes
            .Where(t => t.IsEnum && IsAccessible(t))
            .ToList();

        var constClasses = allTypes
            .Where(t => t.IsClass && IsAccessible(t) && !t.IsGenericTypeDefinition && !typeof(ICodecModel).IsAssignableFrom(t))
            .Where(t => GetConstFields(t).Count > 0)
            .ToList();

        var models = allTypes
            .Where(t => t.IsClass && !t.IsAbstract && !t.IsGenericTypeDefinition && IsAccessible(t))
            .Where(t => typeof(ICodecModel).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) != null)
            .ToList();

        var modelSet = new HashSet<Type>(models);
        var tsNameMap = BuildTsNameMap(enums, constClasses, models);

        string modelsTs = EmitModelsTs(enums, constClasses, models, modelSet, tsNameMap);
        string codecTs = EmitCodecTs(enums, models, modelSet, tsNameMap);

        string modelsPath = Path.Combine(outDir, "models.g.ts");
        string codecPath = Path.Combine(outDir, "codec.g.ts");
        File.WriteAllText(modelsPath, modelsTs, new UTF8Encoding(false));
        File.WriteAllText(codecPath, codecTs, new UTF8Encoding(false));

        Console.WriteLine($"[CodecGen] {enums.Count} enums, {constClasses.Count} const tables, {models.Count} models -> {outDir}");

        if (vectorsPath != null)
        {
            EmitParityVectors(vectorsPath);
            Console.WriteLine($"[CodecGen] parity vectors -> {vectorsPath}");
        }

        return 0;
    }

    static List<Type> GetLoadableTypes(Assembly asm)
    {
        try { return asm.GetTypes().ToList(); }
        catch (ReflectionTypeLoadException ex) { return ex.Types.Where(t => t != null).Cast<Type>().ToList(); }
    }

    static bool IsAccessible(Type t)
    {
        for (Type? c = t; c != null; c = c.DeclaringType)
        {
            if (c.Name.StartsWith("<") || c.Name.EndsWith("__Serializer")) return false;
            if (!c.IsPublic && !c.IsNestedPublic) return false;
        }
        return true;
    }

    static string FullName(Type t)
    {
        var parts = new Stack<string>();
        for (Type? c = t; c != null; c = c.DeclaringType) parts.Push(c.Name);
        string name = string.Join("+", parts);
        return string.IsNullOrEmpty(t.Namespace) ? name : t.Namespace + "." + name;
    }

    static string SimpleTsName(Type t)
    {
        var parts = new Stack<string>();
        for (Type? c = t; c != null; c = c.DeclaringType) parts.Push(c.Name);
        return string.Join("_", parts);
    }

    static Dictionary<Type, string> BuildTsNameMap(List<Type> enums, List<Type> constClasses, List<Type> models)
    {
        var all = enums.Concat(constClasses).Concat(models).ToList();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var t in all)
        {
            string n = SimpleTsName(t);
            counts[n] = counts.TryGetValue(n, out int c) ? c + 1 : 1;
        }
        var map = new Dictionary<Type, string>();
        foreach (var t in all)
        {
            string n = SimpleTsName(t);
            if (counts[n] > 1 && !string.IsNullOrEmpty(t.Namespace))
                n = t.Namespace.Replace('.', '_') + "_" + n;
            map[t] = n;
        }
        return map;
    }

    static List<FieldInfo> GetConstFields(Type t)
    {
        return t.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(f => f.IsLiteral && !f.IsInitOnly &&
                        (f.FieldType == typeof(int) || f.FieldType == typeof(long) || f.FieldType == typeof(string) || f.FieldType == typeof(bool)))
            .ToList();
    }

    sealed class MemberMeta
    {
        public required MemberInfo Symbol;
        public required Type Type;
        public required string Name;
        public required string WireName;
        public bool CanGet;
        public bool CanSet;
    }

    // Common.Generators CodecGenerator.CollectMembers ile birebir ayni sira:
    // turemis siniftan tabana, bildirim sirasinda, once alanlar sonra property'ler.
    static List<MemberMeta> CollectMembers(Type model)
    {
        var fields = new List<MemberMeta>();
        var props = new List<MemberMeta>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (Type? t = model; t != null && t != typeof(object); t = t.BaseType)
        {
            foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (f.IsLiteral || f.IsInitOnly || !seen.Add(f.Name)) continue;
                if (f.GetCustomAttribute<DontSerializeAttribute>() != null) continue;
                fields.Add(new MemberMeta
                {
                    Symbol = f,
                    Type = f.FieldType,
                    Name = f.Name,
                    WireName = f.GetCustomAttribute<CodecNameAttribute>()?.Name ?? f.Name,
                    CanGet = true,
                    CanSet = true,
                });
            }
            foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (p.GetIndexParameters().Length > 0 || !seen.Add(p.Name)) continue;
                if (p.GetCustomAttribute<DontSerializeAttribute>() != null) continue;
                bool canGet = p.GetMethod != null && p.GetMethod.IsPublic;
                bool canSet = p.SetMethod != null && p.SetMethod.IsPublic;
                if (!canGet && !canSet) continue;
                props.Add(new MemberMeta
                {
                    Symbol = p,
                    Type = p.PropertyType,
                    Name = p.Name,
                    WireName = p.GetCustomAttribute<CodecNameAttribute>()?.Name ?? p.Name,
                    CanGet = canGet,
                    CanSet = canSet,
                });
            }
        }
        return fields.Concat(props).ToList();
    }

    static string TsType(Type t, HashSet<Type> modelSet, Dictionary<Type, string> nameMap)
    {
        if (t == typeof(int)) return "number";
        if (t == typeof(long)) return "bigint";
        if (t == typeof(bool)) return "boolean";
        if (t == typeof(float) || t == typeof(double)) return "number";
        if (t == typeof(string)) return "string | null";
        if (t == typeof(DateTime)) return "bigint";
        if (t == typeof(Encoded)) return "Uint8Array | null";
        if (t == typeof(object)) return "unknown";
        if (t.IsEnum) return nameMap.TryGetValue(t, out var en) ? en : "number";

        if (t.IsGenericType)
        {
            var def = t.GetGenericTypeDefinition();
            var args = t.GetGenericArguments();
            if (def == typeof(Nullable<>))
                return TsType(args[0], modelSet, nameMap) + " | null";
            if (def == typeof(List<>))
            {
                string inner = TsType(args[0], modelSet, nameMap);
                return (inner.Contains('|') ? $"({inner})[]" : $"{inner}[]") + " | null";
            }
            if (def == typeof(Dictionary<,>))
            {
                string vt = TsType(args[1], modelSet, nameMap);
                if (args[0] == typeof(string))
                    return $"Record<string, {vt}> | null";
                string kt = TsType(args[0], modelSet, nameMap);
                return $"Map<{kt}, {vt}> | null";
            }
        }

        if (modelSet.Contains(t))
            return nameMap[t] + " | null";

        return "unknown";
    }

    static string DefaultTsExpr(Type t, HashSet<Type> modelSet, Dictionary<Type, string> nameMap)
    {
        if (t == typeof(int) || t == typeof(float) || t == typeof(double)) return "0";
        if (t == typeof(long) || t == typeof(DateTime)) return "0n";
        if (t == typeof(bool)) return "false";
        if (t.IsEnum) return nameMap.TryGetValue(t, out var en) ? $"(0 as {en})" : "0";
        return "null";
    }

    static string EmitModelsTs(
        List<Type> enums,
        List<Type> constClasses,
        List<Type> models,
        HashSet<Type> modelSet,
        Dictionary<Type, string> nameMap)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/> CodecGen — Digitoy.Common.dll -> TypeScript modelleri. Elle duzenleme.");
        sb.AppendLine("// Yeniden uretmek icin: npm run codegen (digitoyclient/games)");
        sb.AppendLine();

        // 1) Enum'lar
        foreach (var e in enums)
        {
            string tn = nameMap[e];
            sb.Append("export const ").Append(tn).AppendLine(" = {");
            var names = Enum.GetNames(e);
            var vals = Enum.GetValues(e);
            for (int i = 0; i < names.Length; i++)
            {
                long v = Convert.ToInt64(vals.GetValue(i), CultureInfo.InvariantCulture);
                sb.Append("  ").Append(names[i]).Append(": ").Append(v).AppendLine(",");
            }
            sb.AppendLine("} as const;");
            sb.Append("export type ").Append(tn).Append(" = (typeof ").Append(tn).Append(")[keyof typeof ").Append(tn).AppendLine("];");
            sb.AppendLine();
        }

        // 2) Sabit tablolar (Endpoint, AuthRequestParams, Gin vb.)
        foreach (var cc in constClasses)
        {
            string tn = nameMap[cc];
            var fields = GetConstFields(cc);
            sb.Append("export const ").Append(tn).AppendLine(" = {");
            foreach (var f in fields)
            {
                object? val = f.GetRawConstantValue();
                sb.Append("  ").Append(f.Name).Append(": ");
                if (val is string s) sb.Append(JsonSerializer.Serialize(s));
                else if (val is bool b) sb.Append(b ? "true" : "false");
                else if (val is long lv) sb.Append(lv.ToString(CultureInfo.InvariantCulture)).Append('n');
                else sb.Append(Convert.ToString(val, CultureInfo.InvariantCulture));
                sb.AppendLine(",");
            }
            sb.AppendLine("} as const;");
            sb.AppendLine();
        }

        // 3) Model interface'leri
        foreach (var m in models)
        {
            string tn = nameMap[m];
            var members = CollectMembers(m);
            sb.Append("export interface ").Append(tn).AppendLine(" {");
            sb.Append("  readonly $type?: ").Append(JsonSerializer.Serialize(tn)).AppendLine(";");
            foreach (var mem in members)
            {
                string tsT = TsType(mem.Type, modelSet, nameMap);
                sb.Append("  ").Append(mem.Name).Append("?: ").Append(tsT).AppendLine(";");
            }
            sb.AppendLine("}");
            sb.AppendLine();
        }

        // 4) Tum modellerin birlesik tipi
        sb.AppendLine("export type CodecModel =");
        for (int i = 0; i < models.Count; i++)
            sb.Append("  | ").Append(nameMap[models[i]]).AppendLine(i == models.Count - 1 ? ";" : "");
        sb.AppendLine();

        return sb.ToString();
    }

    static string EmitCodecTs(List<Type> enums, List<Type> models, HashSet<Type> modelSet, Dictionary<Type, string> nameMap)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/> CodecGen — Digitoy.Common.dll -> TypeScript binary codec. Elle duzenleme.");
        sb.AppendLine("import { BinaryCodec, PacketType, CodecRegistry, type ModelCodec } from \"./codec_core.js\";");
        sb.Append("import type { ");
        sb.Append(string.Join(", ", enums.Concat(models).Select(m => nameMap[m])));
        sb.AppendLine(" } from \"./models.g.js\";");
        sb.AppendLine();

        foreach (var m in models)
        {
            string tn = nameMap[m];
            string wireName = m.GetCustomAttribute<CodecNameAttribute>()?.Name ?? FullName(m);
            var members = CollectMembers(m);

            // Encode
            sb.Append("export function encode").Append(tn).Append("(val: ").Append(tn).Append(" | null | undefined, c: BinaryCodec): void {").AppendLine();
            sb.AppendLine("  if (val == null) { c.writeTag(PacketType.NULL); return; }");
            sb.AppendLine("  c.writeTag(PacketType.DICT);");
            sb.Append("  c.encodeKey(").Append(JsonSerializer.Serialize(wireName)).AppendLine(");");
            foreach (var mem in members)
            {
                if (!mem.CanGet) continue;
                EmitMemberEncode(sb, mem, modelSet, nameMap);
            }
            sb.AppendLine("  c.writeTag(PacketType.EOF);");
            sb.AppendLine("}");
            sb.AppendLine();

            // Decode
            sb.Append("export function decode").Append(tn).Append("(c: BinaryCodec): ").Append(tn).Append(" | null {").AppendLine();
            sb.AppendLine("  const z = c.enterZ();");
            sb.Append("  if (z) { const r = decode").Append(tn).AppendLine("(c); c.exitZ(z); return r; }");
            sb.AppendLine("  const pkt = c.readTag();");
            sb.AppendLine("  if (pkt === PacketType.NULL) return null;");
            sb.AppendLine("  if (pkt !== PacketType.DICT) { c.skip(pkt); return null; }");
            sb.Append("  const typeKey = c.tryReadKey(); if (typeKey !== ").Append(JsonSerializer.Serialize(wireName)).AppendLine(") { c.skipToEof(); return null; }");
            sb.Append("  const obj: ").Append(tn).Append(" = { $type: ").Append(JsonSerializer.Serialize(tn));
            foreach (var mem in members)
            {
                if (!mem.CanSet) continue;
                sb.Append(", ").Append(mem.Name).Append(": ").Append(DefaultTsExpr(mem.Type, modelSet, nameMap));
            }
            sb.AppendLine(" };");
            sb.AppendLine("  while (!c.eof && c.peekTag() !== PacketType.EOF) {");
            sb.AppendLine("    const key = c.tryReadKey();");
            sb.AppendLine("    if (key === null) { c.skip(); continue; }");
            if (members.Count > 0)
            {
                sb.AppendLine("    switch (key) {");
                foreach (var mem in members)
                {
                    sb.Append("      case ").Append(JsonSerializer.Serialize(mem.WireName)).Append(": ");
                    string dec = DecodeExpr(mem.Type, modelSet, nameMap);
                    if (mem.CanSet)
                        sb.Append("obj.").Append(mem.Name).Append(" = ").Append(dec).AppendLine("; break;");
                    else
                        sb.Append("void (").Append(dec).AppendLine("); break;");
                }
                sb.AppendLine("      default: c.skip(); break;");
                sb.AppendLine("    }");
            }
            else
            {
                sb.AppendLine("    c.skip();");
            }
            sb.AppendLine("  }");
            sb.AppendLine("  c.readTag(); // EOF");
            sb.AppendLine("  return obj;");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        // Registry kaydi
        sb.AppendLine("export function registerGeneratedModels(reg: CodecRegistry): void {");
        foreach (var m in models)
        {
            string tn = nameMap[m];
            string wireName = m.GetCustomAttribute<CodecNameAttribute>()?.Name ?? FullName(m);
            sb.Append("  reg.register(")
              .Append(JsonSerializer.Serialize(tn)).Append(", ")
              .Append(JsonSerializer.Serialize(wireName)).Append(", ")
              .Append("{ encode: encode").Append(tn).Append(" as ModelCodec[\"encode\"], decode: decode").Append(tn).AppendLine(" });");
        }
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("export const defaultRegistry = new CodecRegistry();");
        sb.AppendLine("registerGeneratedModels(defaultRegistry);");
        return sb.ToString();
    }

    static void EmitMemberEncode(StringBuilder sb, MemberMeta mem, HashSet<Type> modelSet, Dictionary<Type, string> nameMap)
    {
        string wk = JsonSerializer.Serialize(mem.WireName);
        string v = "val." + mem.Name;
        Type t = mem.Type;

        if (t == typeof(int))
            sb.Append("  c.encodeKey(").Append(wk).Append("); c.encodeInt((").Append(v).AppendLine(" ?? 0) | 0);");
        else if (t == typeof(long))
            sb.Append("  c.encodeKey(").Append(wk).Append("); c.encodeLong(").Append(v).AppendLine(" ?? 0n);");
        else if (t == typeof(bool))
            sb.Append("  c.encodeKey(").Append(wk).Append("); c.encodeBool(!!").Append(v).AppendLine(");");
        else if (t == typeof(float) || t == typeof(double))
            sb.Append("  c.encodeKey(").Append(wk).Append("); c.encodeFloat(").Append(v).AppendLine(" ?? 0);");
        else if (t == typeof(DateTime))
            sb.Append("  c.encodeKey(").Append(wk).Append("); c.encodeDate(").Append(v).AppendLine(" ?? 0n);");
        else if (t.IsEnum)
            sb.Append("  c.encodeKey(").Append(wk).Append("); c.encodeInt((").Append(v).AppendLine(" ?? 0) | 0);");
        else if (t == typeof(string))
            sb.Append("  if (").Append(v).Append(" != null) { c.encodeKey(").Append(wk).Append("); c.encodeString(").Append(v).AppendLine("); }");
        else if (t == typeof(Encoded))
            sb.Append("  if (").Append(v).Append(" != null) { c.encodeKey(").Append(wk).Append("); c.writeRawBytes(").Append(v).AppendLine("); }");
        else if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Nullable<>))
        {
            Type inner = t.GetGenericArguments()[0];
            sb.Append("  if (").Append(v).Append(" != null) { c.encodeKey(").Append(wk).Append("); ")
              .Append(EncodeValueExpr(inner, v, modelSet, nameMap)).AppendLine("; }");
        }
        else if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>))
        {
            Type item = t.GetGenericArguments()[0];
            sb.Append("  if (").Append(v).Append(" != null) { c.encodeKey(").Append(wk).Append("); ")
              .Append(EncodeValueExpr(t, v, modelSet, nameMap)).AppendLine("; }");
        }
        else if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Dictionary<,>))
        {
            sb.Append("  if (").Append(v).Append(" != null) { c.encodeKey(").Append(wk).Append("); ")
              .Append(EncodeValueExpr(t, v, modelSet, nameMap)).AppendLine("; }");
        }
        else if (modelSet.Contains(t))
        {
            sb.Append("  if (").Append(v).Append(" != null) { c.encodeKey(").Append(wk).Append("); encode")
              .Append(nameMap[t]).Append("(").Append(v).AppendLine(", c); }");
        }
        else if (t == typeof(object))
        {
            sb.Append("  if (").Append(v).Append(" != null) { c.encodeKey(").Append(wk).Append("); c.encodeObject(").Append(v).AppendLine("); }");
        }
    }

    static string EncodeValueExpr(Type t, string expr, HashSet<Type> modelSet, Dictionary<Type, string> nameMap)
    {
        if (t == typeof(int) || t.IsEnum) return $"c.encodeInt(({expr}) | 0)";
        if (t == typeof(long)) return $"c.encodeLong({expr})";
        if (t == typeof(bool)) return $"c.encodeBool(!!({expr}))";
        if (t == typeof(float) || t == typeof(double)) return $"c.encodeFloat({expr})";
        if (t == typeof(string)) return $"c.encodeString({expr})";
        if (t == typeof(DateTime)) return $"c.encodeDate({expr})";
        if (t == typeof(Encoded)) return $"({expr} != null ? c.writeRawBytes({expr}) : c.writeTag(PacketType.NULL))";
        if (t == typeof(object)) return $"c.encodeObject({expr})";
        if (modelSet.Contains(t)) return $"encode{nameMap[t]}({expr}, c)";

        if (t.IsGenericType)
        {
            var def = t.GetGenericTypeDefinition();
            var args = t.GetGenericArguments();
            if (def == typeof(Nullable<>))
                return $"({expr} != null ? {EncodeValueExpr(args[0], expr, modelSet, nameMap)} : c.writeTag(PacketType.NULL))";
            if (def == typeof(List<>))
                return $"c.encodeList({expr}, (it) => {EncodeValueExpr(args[0], "it", modelSet, nameMap)})";
            if (def == typeof(Dictionary<,>))
            {
                if (args[0] == typeof(string))
                    return $"c.encodeStringDict({expr}, (dv) => {EncodeValueExpr(args[1], "dv", modelSet, nameMap)})";
                return $"c.encodeMapDict({expr}, (dk) => {EncodeValueExpr(args[0], "dk", modelSet, nameMap)}, (dv) => {EncodeValueExpr(args[1], "dv", modelSet, nameMap)})";
            }
        }
        return $"c.encodeObject({expr})";
    }

    static string DecodeExpr(Type t, HashSet<Type> modelSet, Dictionary<Type, string> nameMap)
    {
        if (t == typeof(int)) return "Number(c.tryDecodeLong()) | 0";
        if (t == typeof(long)) return "c.tryDecodeLong()";
        if (t == typeof(bool)) return "c.tryDecodeBool()";
        if (t == typeof(float) || t == typeof(double)) return "c.tryDecodeFloat()";
        if (t == typeof(string)) return "(c.tryDecodeString() ?? \"\")";
        if (t == typeof(DateTime)) return "c.tryDecodeDate()";
        if (t == typeof(Encoded)) return "c.readRawValue()";
        if (t == typeof(object)) return "c.decodeObject()";
        if (t.IsEnum) return nameMap.TryGetValue(t, out var en) ? $"(Number(c.tryDecodeLong()) | 0) as {en}" : "Number(c.tryDecodeLong()) | 0";
        if (modelSet.Contains(t)) return $"decode{nameMap[t]}(c)";

        if (t.IsGenericType)
        {
            var def = t.GetGenericTypeDefinition();
            var args = t.GetGenericArguments();
            if (def == typeof(Nullable<>))
                return DecodeExpr(args[0], modelSet, nameMap);
            if (def == typeof(List<>))
                return $"c.decodeList(() => {DecodeExpr(args[0], modelSet, nameMap)})";
            if (def == typeof(Dictionary<,>))
            {
                if (args[0] == typeof(string))
                    return $"c.decodeStringDict(() => {DecodeExpr(args[1], modelSet, nameMap)})";
                return $"c.decodeMapDict(() => {DecodeExpr(args[0], modelSet, nameMap)}, () => {DecodeExpr(args[1], modelSet, nameMap)})";
            }
        }
        return "c.decodeObject()";
    }

    // C# M.Codec ile gercek paket vektorleri uret (JS codec parite selftesti icin)
    static void EmitParityVectors(string outPath)
    {
        var codec = new Codec(isClient: true);
        var vectors = new Dictionary<string, string>();

        string EncodeBytes(Action<Codec> fn)
        {
            codec.BeginEncoding();
            fn(codec);
            var seg = codec.GetBuffer();
            var buf = new byte[seg.Count];
            Buffer.BlockCopy(seg.Array!, seg.Offset, buf, 0, seg.Count);
            return Convert.ToBase64String(buf);
        }

        // 1) AuthRequest (string dict + int + nullable stringler)
        var authReq = new AuthRequest
        {
            GameId = 7,
            Token = "tok_abc_123",
            Params = new Dictionary<string, string>
            {
                ["deviceKey"] = "23D567D5-B88A-813F-6DB7-111BDFF0EFFB",
                ["dkMethod"] = "wv",
                ["os"] = "android",
            }
        };
        vectors["authRequestFrame"] = EncodeBytes(c =>
        {
            c.Encode(42L);
            c.Encode((long)Endpoint.AuthLogin);
            c.EncodeObject(authReq);
        });

        // 2) GameActionRequest (long? nullable + 64-bit BigInt + List<long> + null alanlar)
        var actionReq = new GameActionRequest
        {
            GameId = 7,
            PlayerId = 9007199254740999L, // > Number.MAX_SAFE_INTEGER (2^53 + 7)!
            TableId = 123456,
            Bet = null, // nullable null -> wire'da yazilmamali
            Action = GameAction.Discard,
            Params = new List<long> { 12L, -50000L, 4611686018427387904L },
        };
        vectors["gameActionRequestFrame"] = EncodeBytes(c =>
        {
            c.Encode(1001L);
            c.Encode((long)Endpoint.TableAction);
            c.EncodeObject(actionReq);
        });

        // 3) TableState (64-bit Flags bitmask + Dictionary<int, SeatPreview> + Dictionary<int, List<int>> + ZOBJ)
        var table = new TableState
        {
            TableId = 123456,
            GameId = 7,
            TurnNo = 14,
            TurnOwner = 2,
            Phase = TablePhase.Playing,
            SubPhase = TableSubPhase.Idle,
            Flags = (1L << 40) | 256L | 512L, // 32-bit ustu bitmask!
            Bet = 500000L,
            Jackpot = 12500000L,
            ServerTime = 1766040000L,
            Players = new Dictionary<int, SeatPreview>
            {
                [0] = new SeatPreview { PlayerId = 9007199254740999L, Nick = "Ozgur", Balance = 2500000L, Position = 0, Hand = new List<int> { 1, 14, 27, 52 } },
                [2] = new SeatPreview { PlayerId = 10002L, Nick = "Bot_2", Balance = 900000L, Position = 2 },
            },
            Discards = new Dictionary<int, List<int>>
            {
                [-1] = new List<int> { 5, 19, 33 },
            },
            PluginState = new Dictionary<string, long>
            {
                ["round"] = 3L,
                ["bigFlag"] = (1L << 55) + 7L,
            },
        };
        vectors["tableStatePush"] = EncodeBytes(c =>
        {
            c.Encode(-1L);
            c.EncodeObject(table);
        });
        vectors["tableStatePushZ"] = EncodeBytes(c =>
        {
            c.Encode(-1L);
            c.EncodeObjectZ(table);
        });

        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        File.WriteAllText(outPath, JsonSerializer.Serialize(vectors, new JsonSerializerOptions { WriteIndented = true }) + "\n", new UTF8Encoding(false));
    }
}
