// Building style rules: one JSON file decides how whole categories of generic buildings look (styles/building-styles.json).
// Tiles only carry facts (outline, height, roof, kind, tier, seed); this file turns facts into a look on the device,
// so changing every skyscraper is an edit here, never a tile rebuild. Pure C#, no UnityEngine, safe on worker threads.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace BluWorld.World
{
    public sealed class BwSetback { public float At, Inset; }

    public sealed class BwStyle
    {
        public string Name;
        public C4[] Walls, Roof; public C4 Windows; public bool HasWindows;
        public float WindowShare = 0.5f, FloorHeight = 3.6f, GroundFloor = 4.5f; public int MaxBands = 30;
        public List<BwSetback> Setbacks = new List<BwSetback>();
        public float CrownHeight; public C4 CrownColor;               // crown height as a fraction of total height
        public float RoofBoxScale, RoofBoxHeight; public C4 RoofBoxColor;
    }

    public sealed class BwStyleRule
    {
        public string Name; public BwStyle Style;
        public float MinHeight = float.NegativeInfinity, MaxHeight = float.PositiveInfinity, MinArea = 0, MaxArea = float.PositiveInfinity;
        public int MaxTier = 255; public HashSet<int> Kinds; public HashSet<Guid> Ids; public double[] Bbox;   // bbox = W,S,E,N (tile centre)
        public bool Matches(BwBuilding b, float area, double lon, double lat)
        {
            if (Ids != null) return Ids.Contains(b.Id);
            if (b.Height < MinHeight || b.Height >= MaxHeight || area < MinArea || area >= MaxArea || b.Tier > MaxTier) return false;
            if (Kinds != null && !Kinds.Contains(b.Kind)) return false;
            if (Bbox != null && (lon < Bbox[0] || lat < Bbox[1] || lon > Bbox[2] || lat > Bbox[3])) return false;
            return true;
        }
    }

    public sealed class BwStyleSet
    {
        // Must match KIND in pipeline/bake.py.
        public static readonly string[] KindNames = { "generic", "house", "shop", "apartments", "commercial", "industrial", "garage", "shed", "barn",
            "office", "school", "university", "church", "civic", "hospital", "hotel", "roof", "dormitory", "stadium", "farm" };

        public static BwStyleSet Current;   // set once at startup (or on hot reload); null = built-in look everywhere
        public int Version; public readonly List<BwStyleRule> Rules = new List<BwStyleRule>();

        public BwStyle Resolve(BwBuilding b, float area, double lon, double lat)
        {
            foreach (var r in Rules) if (r.Matches(b, area, lon, lat)) return r.Style;
            return null;
        }

        public static BwStyleSet Parse(string json)
        {
            var root = (Dictionary<string, object>)new Json(json).Value();
            var set = new BwStyleSet { Version = (int)Num(root, "version", 1) };
            foreach (Dictionary<string, object> r in (List<object>)root["rules"])
            {
                var rule = new BwStyleRule { Name = Str(r, "name") };
                var m = r.ContainsKey("match") ? (Dictionary<string, object>)r["match"] : new Dictionary<string, object>();
                rule.MinHeight = (float)Num(m, "minHeight", float.NegativeInfinity); rule.MaxHeight = (float)Num(m, "maxHeight", float.PositiveInfinity);
                rule.MinArea = (float)Num(m, "minArea", 0); rule.MaxArea = (float)Num(m, "maxArea", float.PositiveInfinity); rule.MaxTier = (int)Num(m, "maxTier", 255);
                if (m.ContainsKey("kinds")) { rule.Kinds = new HashSet<int>(); foreach (var k in (List<object>)m["kinds"]) { int i = Array.IndexOf(KindNames, (string)k); if (i < 0) throw new FormatException("unknown kind " + k); rule.Kinds.Add(i); } }
                if (m.ContainsKey("ids")) { rule.Ids = new HashSet<Guid>(); foreach (var k in (List<object>)m["ids"]) rule.Ids.Add(Guid.Parse((string)k)); }
                if (m.ContainsKey("bbox")) { var l = (List<object>)m["bbox"]; rule.Bbox = new[] { (double)l[0], (double)l[1], (double)l[2], (double)l[3] }; }
                var s = (Dictionary<string, object>)r["style"]; var st = new BwStyle { Name = rule.Name };
                st.Walls = Cols(s, "walls"); st.Roof = Cols(s, "roof");
                if (s.ContainsKey("windows")) { st.Windows = Hex((string)s["windows"]); st.HasWindows = true; }
                st.WindowShare = (float)Num(s, "windowShare", 0.5); st.FloorHeight = Math.Max(2.5f, (float)Num(s, "floorHeight", 3.6));
                st.GroundFloor = (float)Num(s, "groundFloor", 4.5); st.MaxBands = (int)Num(s, "maxBands", 30);
                if (s.ContainsKey("setbacks")) foreach (Dictionary<string, object> sb in (List<object>)s["setbacks"]) st.Setbacks.Add(new BwSetback { At = (float)Num(sb, "at", 1), Inset = (float)Num(sb, "inset", 0) });
                st.Setbacks.Sort((a, b) => a.At.CompareTo(b.At));
                if (s.ContainsKey("crown")) { var c = (Dictionary<string, object>)s["crown"]; st.CrownHeight = (float)Num(c, "height", 0); st.CrownColor = Hex(Str(c, "color") ?? "#404040"); }
                if (s.ContainsKey("roofBox")) { var c = (Dictionary<string, object>)s["roofBox"]; st.RoofBoxScale = (float)Num(c, "scale", 0.4); st.RoofBoxHeight = (float)Num(c, "height", 3); st.RoofBoxColor = Hex(Str(c, "color") ?? "#606060"); }
                if (st.Walls == null || st.Walls.Length == 0) throw new FormatException("rule " + rule.Name + " needs walls");
                if (st.Roof == null || st.Roof.Length == 0) st.Roof = new[] { new C4(140, 140, 138) };
                rule.Style = st; set.Rules.Add(rule);
            }
            return set;
        }

        static double Num(Dictionary<string, object> d, string k, double def) { object v; return d.TryGetValue(k, out v) && v is double ? (double)v : def; }
        static string Str(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) ? v as string : null; }
        static C4[] Cols(Dictionary<string, object> d, string k)
        {
            object v; if (!d.TryGetValue(k, out v)) return null; var l = (List<object>)v; var a = new C4[l.Count];
            for (int i = 0; i < a.Length; i++) a[i] = Hex((string)l[i]); return a;
        }
        public static C4 Hex(string h)
        {
            h = h.TrimStart('#'); if (h.Length != 6) throw new FormatException("bad color " + h);
            return new C4(byte.Parse(h.Substring(0, 2), NumberStyles.HexNumber), byte.Parse(h.Substring(2, 2), NumberStyles.HexNumber), byte.Parse(h.Substring(4, 2), NumberStyles.HexNumber));
        }

        // Minimal JSON reader (objects, arrays, strings, numbers, true/false/null). Numbers come back as double.
        sealed class Json
        {
            readonly string s; int p;
            public Json(string s) { this.s = s; }
            void Ws() { while (p < s.Length && char.IsWhiteSpace(s[p])) p++; }
            public object Value()
            {
                Ws(); char c = s[p];
                if (c == '{') { p++; var d = new Dictionary<string, object>(); Ws(); if (s[p] == '}') { p++; return d; }
                    while (true) { Ws(); var k = (string)Value(); Ws(); p++; /* : */ d[k] = Value(); Ws(); if (s[p++] == '}') return d; } }
                if (c == '[') { p++; var l = new List<object>(); Ws(); if (s[p] == ']') { p++; return l; }
                    while (true) { l.Add(Value()); Ws(); if (s[p++] == ']') return l; } }
                if (c == '"') { p++; var b = new StringBuilder();
                    while (s[p] != '"') { if (s[p] == '\\') { p++; char e = s[p]; b.Append(e == 'n' ? '\n' : e == 't' ? '\t' : e == 'u' ? (char)Convert.ToInt32(s.Substring(p + 1, 4), 16) : e); if (e == 'u') p += 4; } else b.Append(s[p]); p++; }
                    p++; return b.ToString(); }
                if (s.Substring(p).StartsWith("true")) { p += 4; return true; }
                if (s.Substring(p).StartsWith("false")) { p += 5; return false; }
                if (s.Substring(p).StartsWith("null")) { p += 4; return null; }
                int st = p; while (p < s.Length && "+-0123456789.eE".IndexOf(s[p]) >= 0) p++;
                return double.Parse(s.Substring(st, p - st), CultureInfo.InvariantCulture);
            }
        }
    }
}
