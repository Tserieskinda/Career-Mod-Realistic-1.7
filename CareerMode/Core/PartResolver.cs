using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SFS;
using SFS.Parts.Modules;
using UnityEngine;

namespace CareerMode.Core
{
    /// <summary>
    /// Maps builder part ids (e.g. "Fuel Tank@4", "Fairing@3") to one or more game VariantRefs.
    /// Reads Data/part_aliases.json (or embedded fallback), supports single strings, arrays,
    /// "__ignore" for non-1.7 parts, and "@width:PartName:TargetWidth" dynamic matching.
    /// </summary>
    public static class PartResolver
    {
        private const string AliasesFileName = "part_aliases.json";
        private static Dictionary<string, string[]> aliases = new Dictionary<string, string[]>();
        public static readonly HashSet<string> Unresolved = new HashSet<string>();
        public static readonly HashSet<string> Ignored = new HashSet<string>();

        public static void LoadAliases(string modFolder)
        {
            aliases = new Dictionary<string, string[]>();
            string path = Path.Combine(Path.Combine(modFolder ?? "", "Data"), AliasesFileName);
            string json = null;

            if (File.Exists(path))
            {
                try { json = File.ReadAllText(path); }
                catch (Exception e) { CareerLog.Error("Failed reading " + path + ": " + e.Message); }
            }
            else
            {
                json = ReadEmbedded();
                if (!string.IsNullOrEmpty(json))
                    CareerLog.Info("Using built-in part_aliases.json (copy Data/part_aliases.json next to DLL to customise).");
            }

            if (string.IsNullOrEmpty(json)) return;

            try
            {
                JObject obj = JObject.Parse(json);
                foreach (JProperty prop in obj.Properties())
                {
                    if (prop.Value.Type == JTokenType.String)
                    {
                        aliases[prop.Name] = new[] { prop.Value.Value<string>() };
                    }
                    else if (prop.Value.Type == JTokenType.Array)
                    {
                        var list = new List<string>();
                        foreach (JToken tok in (JArray)prop.Value)
                        {
                            string s = tok.Value<string>();
                            if (!string.IsNullOrEmpty(s)) list.Add(s);
                        }
                        aliases[prop.Name] = list.ToArray();
                    }
                }
                CareerLog.Info("Loaded " + aliases.Count + " part alias rules.");
            }
            catch (Exception e) { CareerLog.Error("Bad part_aliases.json: " + e.Message); }
        }

        private static string ReadEmbedded()
        {
            using (Stream st = typeof(PartResolver).Assembly.GetManifestResourceStream(AliasesFileName))
            {
                if (st == null) return null;
                using (StreamReader r = new StreamReader(st)) return r.ReadToEnd();
            }
        }

        public static List<VariantRef> ResolveAll(string builderId)
        {
            var results = new List<VariantRef>();
            if (string.IsNullOrEmpty(builderId)) return results;

            Dictionary<string, VariantRef> variants = Base.partsLoader.partVariants;
            string[] mapped;
            if (aliases != null && aliases.TryGetValue(builderId, out mapped) && mapped != null)
            {
                foreach (string entry in mapped)
                {
                    if (entry == "__ignore")
                    {
                        Ignored.Add(builderId);
                        return results;
                    }

                    if (entry.StartsWith("@width:", StringComparison.Ordinal))
                    {
                        AddWidthMatched(entry, variants, results);
                        continue;
                    }

                    VariantRef aliased;
                    if (variants.TryGetValue(entry, out aliased) && !results.Contains(aliased))
                        results.Add(aliased);
                }

                if (results.Count > 0) return results;
            }

            // Fallback: exact part.name match (for un-suffixed vanilla parts like "Capsule", "Hornet Engine", etc.)
            VariantRef best = null;
            foreach (KeyValuePair<string, VariantRef> kv in variants)
            {
                VariantRef v = kv.Value;
                if (v.part == null) continue;
                if (v.part.name != builderId) continue;
                if (best == null || (v.variantIndex_A < best.variantIndex_A) ||
                    (v.variantIndex_A == best.variantIndex_A && v.variantIndex_B < best.variantIndex_B))
                    best = v;
            }

            if (best != null)
            {
                results.Add(best);
                return results;
            }

            Unresolved.Add(builderId);
            return results;
        }

        private static void AddWidthMatched(string rule, Dictionary<string, VariantRef> variants, List<VariantRef> results)
        {
            // Format: "@width:<partName>:<widthNumber>"
            string[] parts = rule.Split(':');
            if (parts.Length != 3) return;
            string partName = parts[1];
            float targetWidth;
            if (!float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out targetWidth)) return;

            foreach (KeyValuePair<string, VariantRef> kv in variants)
            {
                VariantRef v = kv.Value;
                if (v == null || v.part == null || v.part.name != partName) continue;
                float w;
                if (TryGetVariantWidth(v, out w) && Mathf.Abs(w - targetWidth) <= 0.35f)
                {
                    if (!results.Contains(v)) results.Add(v);
                }
            }

            // If a Fairing variant uses meter-scaled width (e.g. 2*targetWidth) or no width variable:
            if (results.Count == 0)
            {
                foreach (KeyValuePair<string, VariantRef> kv in variants)
                {
                    VariantRef v = kv.Value;
                    if (v == null || v.part == null || v.part.name != partName) continue;
                    float w;
                    if (TryGetVariantWidth(v, out w) && Mathf.Abs(w - targetWidth * 2f) <= 0.45f)
                    {
                        if (!results.Contains(v)) results.Add(v);
                    }
                }
            }

            // Final fallback for multi-variant Fairings when variants don't expose width variables
            if (results.Count == 0 && partName == "Fairing")
            {
                int tier = Mathf.Clamp(Mathf.RoundToInt(targetWidth) - 2, 0, 5);
                var group0 = new List<VariantRef>();
                var group1 = new List<VariantRef>();
                foreach (KeyValuePair<string, VariantRef> kv in variants)
                {
                    VariantRef v = kv.Value;
                    if (v == null || v.part == null || v.part.name != "Fairing") continue;
                    if (v.variantIndex_A == 0) group0.Add(v);
                    else group1.Add(v);
                }
                group0.Sort((a, b) => a.variantIndex_B.CompareTo(b.variantIndex_B));
                group1.Sort((a, b) => a.variantIndex_B.CompareTo(b.variantIndex_B));

                if (group0.Count > 0)
                {
                    int idx0 = Mathf.Clamp(tier, 0, group0.Count - 1);
                    if (!results.Contains(group0[idx0])) results.Add(group0[idx0]);
                }
                if (group1.Count > 0)
                {
                    int start = Mathf.Clamp(tier * 2, 0, group1.Count - 1);
                    int end = tier == 5 ? group1.Count - 1 : Mathf.Min(group1.Count - 1, start + 1);
                    for (int i = start; i <= end; i++)
                    {
                        if (!results.Contains(group1[i])) results.Add(group1[i]);
                    }
                }
            }
        }

        private static readonly string[] WidthVarPriority =
            { "width_original", "width", "width_a", "width_b", "size" };

        public static bool TryGetVariantWidth(VariantRef v, out float width)
        {
            width = 0f;
            if (v == null) return false;
            try
            {
                Variants.Variant variant = v.GetVariant();
                if (variant != null && variant.changes != null)
                {
                    foreach (string key in WidthVarPriority)
                    {
                        foreach (var ch in variant.changes)
                        {
                            if (ch.name == key)
                            {
                                width = (float)ch.numberValue;
                                return true;
                            }
                        }
                    }
                }

                if (v.part != null && v.part.variablesModule != null && v.part.variablesModule.doubleVariables != null)
                {
                    foreach (string key in WidthVarPriority)
                    {
                        if (v.part.variablesModule.doubleVariables.Has(key))
                        {
                            width = (float)v.part.variablesModule.doubleVariables.GetValue(key);
                            return true;
                        }
                    }
                }
            }
            catch { }
            return false;
        }
    }
}
