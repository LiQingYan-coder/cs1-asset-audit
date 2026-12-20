// 资产体检 AssetAudit —— 城市天际线1 只读统计 mod（2026-12-20）
// 用途：回答「我加载了哪些 DLC 的东西、城里实际用到了哪些」，给裁 DLC 减内存做依据。
// 做法：读档完成后遍历已加载的建筑/道路/道具/树/车辆预制资产，按 PrefabInfo 上的
//   m_requiredExpansion / m_requiredModderPack1/2 / m_dlcRequired 归到各 DLC；
//   再扫当前城市里摆着的建筑、道路、道具、树、车辆（含建筑自带的道具/树/子建筑/路径、道路车道上的道具/树），
//   标出每个预制资产「用到 / 没用到」，并估算贴图内存。结果写成 CSV，不改存档、不打补丁。
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml.Serialization;
using ColossalFramework;
using ColossalFramework.IO;
using ColossalFramework.UI;
using ICities;
using UnityEngine;

namespace AssetAudit
{
    // 设置页控件统一走这里：原版标签很窄，长文字会压到控件上。标签只放短标题，括号里的说明放悬停提示。
    static class UIx
    {
        static void Split(string s, out string main, out string tip)
        {
            int i = s.IndexOf('（'); if (i < 0) i = s.IndexOf('(');
            if (i > 0) { main = s.Substring(0, i).TrimEnd(); tip = s.Substring(i).Trim('（', '）', '(', ')', ' '); } else { main = s; tip = ""; }
        }
        public static object Check(UIHelperBase g, string label, bool val, OnCheckChanged cb)
        {
            string main, tip; Split(label, out main, out tip);
            var c = g.AddCheckbox(main, val, cb) as UICheckBox;
            if (c != null) { if (tip.Length > 0) c.tooltip = tip; if (c.label != null) { c.label.wordWrap = false; c.label.autoSize = true; } }
            return c;
        }
    }

    public class Mod : LoadingExtensionBase, IUserMod
    {
        public const string Version = "0.1.0";
        public string Name => "资产体检 AssetAudit 0.1.0";
        public string Description => "只读：统计每个 DLC 加载了多少建筑/道路/道具/树/车辆、当前城市实际用到多少，导出 CSV。不改存档。";

        static Settings s => Settings.I;
        static UILabel status;

        public void OnEnabled() { Settings.Load(); }
        public void OnDisabled() { Audit.InGame = false; }

        public override void OnLevelLoaded(LoadMode mode)
        {
            Audit.InGame = mode == LoadMode.LoadGame || mode == LoadMode.NewGame || mode == LoadMode.NewGameFromScenario || mode == LoadMode.LoadScenario;
            if (Audit.InGame && s.AutoExport) Audit.Run("读档后自动");
        }
        public override void OnLevelUnloading() { Audit.InGame = false; }

        public void OnSettingsUI(UIHelperBase helper)
        {
            var g = helper.AddGroup("资产体检（只读，不改存档）");
            UIx.Check(g, "读档后自动导出（默认开；进城后自动跑一次，结果在下面的文件夹里）", s.AutoExport, b => { s.AutoExport = b; Settings.Save(); });
            UIx.Check(g, "导出每个预制资产的明细（默认开；关掉只导出按 DLC 汇总的表）", s.ExportDetails, b => { s.ExportDetails = b; Settings.Save(); });
            g.AddButton("立即导出（要先进入城市）", () => { Audit.Run("手动"); SetStatus(); });
            g.AddButton("打开导出文件夹", () => { Directory.CreateDirectory(Audit.Dir); Application.OpenURL("file:///" + Audit.Dir.Replace('\\', '/')); });
            g.AddButton("恢复默认设置", () => { Settings.I = new Settings(); Settings.Save(); Debug.Log("[资产体检] 已恢复默认设置，重开设置页可看到"); });
            try
            {
                var panel = ((UIHelper)g).self as UIComponent;
                if (panel != null)
                {
                    status = panel.AddUIComponent<UILabel>();
                    status.isInteractive = false; status.autoSize = false; status.wordWrap = true; status.width = 640f; status.height = 60f; status.textScale = 0.85f;
                    SetStatus();
                }
            }
            catch (Exception e) { Debug.LogWarning("[资产体检] 状态标签创建失败: " + e.Message); }
        }

        static void SetStatus() { if (status != null) status.text = "上次结果：" + Audit.LastResult + "\n导出位置：" + Audit.Dir; }
    }

    public class Settings
    {
        public bool AutoExport = true, ExportDetails = true;
        public static Settings I = new Settings();
        static string FilePath => Path.Combine(DataLocation.localApplicationData, "AssetAudit.xml");
        public static void Load()
        {
            try { if (File.Exists(FilePath)) using (var r = new StreamReader(FilePath)) I = (Settings)new XmlSerializer(typeof(Settings)).Deserialize(r); }
            catch (Exception e) { Debug.LogWarning("[资产体检] 读设置失败，用默认值: " + e.Message); I = new Settings(); }
        }
        public static void Save()
        {
            try { using (var w = new StreamWriter(FilePath)) new XmlSerializer(typeof(Settings)).Serialize(w, I); }
            catch (Exception e) { Debug.LogWarning("[资产体检] 存设置失败: " + e.Message); }
        }
    }

    static class Audit
    {
        public static bool InGame;
        public static string LastResult = "本次启动还没导出过";
        public static string Dir => Path.Combine(DataLocation.localApplicationData, "AssetAudit");

        class Row
        {
            public string Type, Name, Tags;
            public int Placed;        // 直接摆在城里的实例数
            public bool Used;         // 直接摆放，或被摆放的建筑/道路引用
            public long TexEst, TexRuntime, MeshRuntime;
            public int Verts;
            public List<Texture> Tex = new List<Texture>();
        }

        static Dictionary<PrefabInfo, Row> rows;
        static HashSet<PrefabInfo> visited;

        public static void Run(string why)
        {
            if (!InGame) { LastResult = "没在城市里，没导出（" + why + "）"; Debug.Log("[资产体检] " + LastResult); return; }
            var t0 = DateTime.Now;
            try
            {
                rows = new Dictionary<PrefabInfo, Row>(); visited = new HashSet<PrefabInfo>();
                Collect<BuildingInfo>("建筑"); Collect<NetInfo>("道路"); Collect<PropInfo>("道具"); Collect<TreeInfo>("树"); Collect<VehicleInfo>("车辆");
                CountPlaced();
                foreach (var r in rows) Measure(r.Key, r.Value);
                string city = "未命名";
                try { var md = Singleton<SimulationManager>.instance.m_metaData; if (md != null && !string.IsNullOrEmpty(md.m_CityName)) city = md.m_CityName; } catch { }
                foreach (var c in Path.GetInvalidFileNameChars()) city = city.Replace(c, '_');
                Directory.CreateDirectory(Dir);
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string sum = Path.Combine(Dir, city + "_" + stamp + "_summary.csv");
                WriteSummary(sum, city, why);
                if (Settings.I.ExportDetails) WriteDetails(Path.Combine(Dir, city + "_" + stamp + "_prefabs.csv"));
                int used = 0; foreach (var r in rows.Values) if (r.Used) used++;
                LastResult = string.Format("{0} {1}：已加载 {2} 个预制资产，城里用到 {3} 个，用时 {4:0.0} 秒 → {5}",
                    DateTime.Now.ToString("HH:mm:ss"), why, rows.Count, used, (DateTime.Now - t0).TotalSeconds, Path.GetFileName(sum));
                Debug.Log("[资产体检] " + LastResult);
            }
            catch (Exception e) { LastResult = "导出失败：" + e.Message; Debug.LogError("[资产体检] 导出失败: " + e); }
            finally { rows = null; visited = null; }
        }

        static void Collect<T>(string type) where T : PrefabInfo
        {
            uint n = (uint)PrefabCollection<T>.LoadedCount();
            for (uint i = 0; i < n; i++)
            {
                var p = PrefabCollection<T>.GetLoaded(i);
                if (p == null || rows.ContainsKey(p)) continue;
                rows[p] = new Row { Type = type, Name = p.name, Tags = Tags(p) };
            }
        }

        static string Tags(PrefabInfo p)
        {
            var l = new List<string>();
            if ((int)p.m_requiredExpansion != 0) l.Add(p.m_requiredExpansion.ToString());
            if ((int)p.m_requiredModderPack1 != 0) l.Add(p.m_requiredModderPack1.ToString());
            if ((int)p.m_requiredModderPack2 != 0) l.Add(p.m_requiredModderPack2.ToString());
            if ((int)p.m_dlcRequired != 0) l.Add("old:" + p.m_dlcRequired.ToString());
            return l.Count == 0 ? "原版" : string.Join(" | ", l.ToArray()).Replace(", ", "+");
        }

        // ---------- 城里用到了什么 ----------
        static void Mark(PrefabInfo p, bool direct)
        {
            if (p == null) return;
            Row r; if (!rows.TryGetValue(p, out r)) return;
            if (direct) r.Placed++;
            r.Used = true;
        }

        static void CountPlaced()
        {
            var bm = Singleton<BuildingManager>.instance.m_buildings.m_buffer;
            for (int i = 1; i < bm.Length; i++)
                if ((bm[i].m_flags & Building.Flags.Created) != 0 && (bm[i].m_flags & Building.Flags.Deleted) == 0) { var bi = bm[i].Info; Mark(bi, true); UseBuilding(bi); }

            var seg = Singleton<NetManager>.instance.m_segments.m_buffer;
            for (int i = 1; i < seg.Length; i++)
                if ((seg[i].m_flags & NetSegment.Flags.Created) != 0) { var ni = seg[i].Info; Mark(ni, true); UseNet(ni); }
            var nodes = Singleton<NetManager>.instance.m_nodes.m_buffer;
            for (int i = 1; i < nodes.Length; i++)
                if ((nodes[i].m_flags & NetNode.Flags.Created) != 0) { var ni = nodes[i].Info; Mark(ni, false); UseNet(ni); }

            var props = Singleton<PropManager>.instance.m_props.m_buffer;
            for (int i = 1; i < props.Length; i++)
                if ((props[i].m_flags & 1) != 0 && (props[i].m_flags & 2) == 0) { var pi = props[i].Info; Mark(pi, true); UseProp(pi); }

            var trees = Singleton<TreeManager>.instance.m_trees.m_buffer;
            for (int i = 1; i < trees.Length; i++)
                if ((trees[i].m_flags & 1) != 0 && (trees[i].m_flags & 2) == 0) { var ti = trees[i].Info; Mark(ti, true); UseTree(ti); }

            var veh = Singleton<VehicleManager>.instance.m_vehicles.m_buffer;
            for (int i = 1; i < veh.Length; i++)
                if ((veh[i].m_flags & Vehicle.Flags.Created) != 0) Mark(veh[i].Info, true);
            var parked = Singleton<VehicleManager>.instance.m_parkedVehicles.m_buffer;
            for (int i = 1; i < parked.Length; i++)
                if ((parked[i].m_flags & 1) != 0) Mark(parked[i].Info, true);
        }

        static void UseBuilding(BuildingInfo b)
        {
            if (b == null || !visited.Add(b)) return;
            Mark(b, false);
            if (b.m_props != null) foreach (var p in b.m_props) { if (p == null) continue; UseProp(p.m_prop); UseProp(p.m_finalProp); UseTree(p.m_tree); UseTree(p.m_finalTree); }
            if (b.m_subBuildings != null) foreach (var s in b.m_subBuildings) if (s != null) UseBuilding(s.m_buildingInfo);
            if (b.m_paths != null) foreach (var p in b.m_paths) if (p != null) { UseNet(p.m_netInfo); UseNet(p.m_finalNetInfo); }
        }

        static void UseNet(NetInfo n)
        {
            if (n == null || !visited.Add(n)) return;
            Mark(n, false);
            if (n.m_lanes == null) return;
            foreach (var lane in n.m_lanes)
            {
                if (lane == null || lane.m_laneProps == null || lane.m_laneProps.m_props == null) continue;
                foreach (var p in lane.m_laneProps.m_props) { if (p == null) continue; UseProp(p.m_prop); UseProp(p.m_finalProp); UseTree(p.m_tree); UseTree(p.m_finalTree); }
            }
        }

        static void UseProp(PropInfo p)
        {
            if (p == null || !visited.Add(p)) return;
            Mark(p, false);
            if (p.m_variations != null) foreach (var v in p.m_variations) { UseProp(v.m_prop); UseProp(v.m_finalProp); }
        }

        static void UseTree(TreeInfo t)
        {
            if (t == null || !visited.Add(t)) return;
            Mark(t, false);
            if (t.m_variations != null) foreach (var v in t.m_variations) { UseTree(v.m_tree); UseTree(v.m_finalTree); }
        }

        // ---------- 内存估算 ----------
        static readonly string[] TexProps = { "_MainTex", "_XYSMap", "_ACIMap", "_APRMap", "_XYCAMap", "_BumpMap" };

        static void Measure(PrefabInfo p, Row r)
        {
            var mats = new List<Material>(); var meshes = new List<Mesh>();
            var b = p as BuildingInfoBase;
            if (b != null) { mats.Add(b.m_material); mats.Add(b.m_extraMaterial); mats.Add(b.m_lodMaterial); meshes.Add(b.m_mesh); meshes.Add(b.m_lodMesh); }
            var pr = p as PropInfo;
            if (pr != null) { mats.Add(pr.m_material); mats.Add(pr.m_lodMaterial); meshes.Add(pr.m_mesh); meshes.Add(pr.m_lodMesh); }
            var tr = p as TreeInfo;
            if (tr != null) { mats.Add(tr.m_material); mats.Add(tr.m_renderMaterial); meshes.Add(tr.m_mesh); }
            var vb = p as VehicleInfoBase;
            if (vb != null) { mats.Add(vb.m_material); mats.Add(vb.m_lodMaterial); mats.Add(vb.m_undergroundMaterial); meshes.Add(vb.m_mesh); meshes.Add(vb.m_lodMesh); }
            var ni = p as NetInfo;
            if (ni != null)
            {
                if (ni.m_segments != null) foreach (var sg in ni.m_segments) if (sg != null) { mats.Add(sg.m_material); mats.Add(sg.m_lodMaterial); meshes.Add(sg.m_mesh); meshes.Add(sg.m_lodMesh); }
                if (ni.m_nodes != null) foreach (var nd in ni.m_nodes) if (nd != null) { mats.Add(nd.m_material); mats.Add(nd.m_lodMaterial); meshes.Add(nd.m_mesh); meshes.Add(nd.m_lodMesh); }
            }
            var seen = new HashSet<int>();
            foreach (var m in mats)
            {
                if (m == null) continue;
                foreach (var name in TexProps)
                {
                    if (!m.HasProperty(name)) continue;
                    var t = m.GetTexture(name);
                    if (t == null || !seen.Add(t.GetInstanceID())) continue;
                    r.Tex.Add(t);
                    r.TexEst += EstimateBytes(t);
                    try { r.TexRuntime += UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(t); } catch { }
                }
            }
            var seenMesh = new HashSet<int>();
            foreach (var mesh in meshes)
            {
                if (mesh == null || !seenMesh.Add(mesh.GetInstanceID())) continue;
                r.Verts += mesh.vertexCount;
                try { r.MeshRuntime += UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(mesh); } catch { }
            }
        }

        static long EstimateBytes(Texture t)
        {
            var t2 = t as Texture2D;
            float bpp = 32f; bool mips = true;
            if (t2 != null)
            {
                mips = t2.mipmapCount > 1;
                switch (t2.format)
                {
                    case TextureFormat.DXT1: bpp = 4f; break;
                    case TextureFormat.DXT5: case TextureFormat.Alpha8: bpp = 8f; break;
                    case TextureFormat.RGB24: bpp = 24f; break;
                    case TextureFormat.RGB565: case TextureFormat.ARGB4444: case TextureFormat.RGBA4444: bpp = 16f; break;
                    default: bpp = 32f; break;
                }
            }
            double bytes = (double)t.width * t.height * bpp / 8.0;
            if (mips) bytes *= 4.0 / 3.0;
            return (long)bytes;
        }

        // ---------- 输出 ----------
        static string Q(string s) { s = s ?? ""; return s.IndexOfAny(new[] { ',', '"', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s; }
        static string MB(long b) { return (b / 1048576.0).ToString("0.00"); }

        class Group { public int Loaded, Used, Placed; public HashSet<int> TexAll = new HashSet<int>(), TexUnused = new HashSet<int>(); public long EstAll, EstUnused, RtAll, RtUnused; public long Verts, VertsUnused; }

        static void WriteSummary(string path, string city, string why)
        {
            // 按「来源标签 + 类型」汇总；贴图在组内按对象去重
            var groups = new SortedDictionary<string, Group>(StringComparer.Ordinal);
            var texUsedAnywhere = new HashSet<int>();
            foreach (var r in rows.Values) if (r.Used) foreach (var t in r.Tex) texUsedAnywhere.Add(t.GetInstanceID());
            foreach (var r in rows.Values)
            {
                string key = r.Tags + "," + r.Type;
                Group g; if (!groups.TryGetValue(key, out g)) groups[key] = g = new Group();
                g.Loaded++; if (r.Used) g.Used++; g.Placed += r.Placed; g.Verts += r.Verts; if (!r.Used) g.VertsUnused += r.Verts;
                foreach (var t in r.Tex)
                {
                    int id = t.GetInstanceID(); long est = EstimateBytes(t); long rt = 0;
                    try { rt = UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(t); } catch { }
                    if (g.TexAll.Add(id)) { g.EstAll += est; g.RtAll += rt; }
                    // 只有城里任何地方都没用到的贴图，才算「关掉能省」
                    if (!r.Used && !texUsedAnywhere.Contains(id) && g.TexUnused.Add(id)) { g.EstUnused += est; g.RtUnused += rt; }
                }
            }
            using (var w = new StreamWriter(path, false, new UTF8Encoding(true)))
            {
                w.WriteLine("# 资产体检 " + Mod.Version + "，城市：" + city + "，时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "，触发：" + why + "，游戏版本：" + BuildConfig.applicationVersion);
                try
                {
                    w.WriteLine("# Unity 已分配 " + MB(UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong()) + " MB，已保留 " + MB(UnityEngine.Profiling.Profiler.GetTotalReservedMemoryLong()) +
                                " MB，Mono 堆已用 " + MB(UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong()) + " MB，GC 统计 " + MB(GC.GetTotalMemory(false)) + " MB");
                }
                catch (Exception e) { w.WriteLine("# Unity 内存统计读不到：" + e.Message); }
                w.WriteLine("# 「用到」= 直接摆在城里，或被摆着的建筑/道路引用（自带道具、树、子建筑、车道道具）。「原版」= 不需要任何 DLC。贴图 MB 为估算（按尺寸和压缩格式），runtime 列是 Unity 自报值（发布版可能为 0）");
                w.WriteLine("来源标签,类型,已加载,城里用到,没用到,直接摆放实例,贴图估算MB_全部,贴图估算MB_没用到且别处也没用,贴图runtimeMB_全部,贴图runtimeMB_没用到,顶点数_全部,顶点数_没用到");
                foreach (var kv in groups)
                {
                    var g = kv.Value; var parts = kv.Key.Split(',');
                    w.WriteLine(string.Join(",", new[] { Q(parts[0]), parts[1], g.Loaded.ToString(), g.Used.ToString(), (g.Loaded - g.Used).ToString(), g.Placed.ToString(),
                        MB(g.EstAll), MB(g.EstUnused), MB(g.RtAll), MB(g.RtUnused), g.Verts.ToString(), g.VertsUnused.ToString() }));
                }
            }
        }

        static void WriteDetails(string path)
        {
            using (var w = new StreamWriter(path, false, new UTF8Encoding(true)))
            {
                w.WriteLine("类型,预制资产名,来源标签,城里用到,直接摆放实例,贴图数,贴图估算MB,贴图runtimeMB,网格runtimeMB,顶点数");
                foreach (var r in rows.Values)
                    w.WriteLine(string.Join(",", new[] { r.Type, Q(r.Name), Q(r.Tags), r.Used ? "是" : "否", r.Placed.ToString(), r.Tex.Count.ToString(), MB(r.TexEst), MB(r.TexRuntime), MB(r.MeshRuntime), r.Verts.ToString() }));
            }
        }
    }
}
