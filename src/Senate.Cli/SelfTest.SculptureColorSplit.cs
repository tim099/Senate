// 淨室驗收（照顏色分材質；Tim 2026-12-21「子模組可以指定任意色為指定材質（例如鐵混木 混空氣）」「split 在匯出流程做」）——
// ① 🔴 沒寫 split ⇒ 檔頭沒有 materials（跟以前一樣）。
// ② 寫了 ⇒ 逐格：規則抓到的照規則（混合寫法）、沒抓到的照這一層的 material；底下明寫的（inner teak）規則蓋不過；
//    底下沒寫的（只是繼承）規則照樣判；顏色照這一層換完色之後的（recolor 36→50 ⇒ 50 的規則抓到、36 的規則 0 格）。
//    檔頭 materials.colorHard = false；讀數 vxk_split_voxels、vxk_split_zero（0 格的規則照列）。
// ③ split_render 同一套（146 ⇒ smooth 1 格）。
// ④ 格子那一段（座標、顏色、checksum）跟沒寫時逐格相同 —— 只改 meta。
// ⑤ 🔴 寫錯的擋下、未寫入：比例加起來 > 1、色號 300、值是數字、render 不是 smooth｜voxel。
// ⑥ 只寫 none ⇒ 檔頭有空的 materials、colorHard = false（宣告「這艘沒有照顏色的鐵」）。
using Senate.Core;
using SCP.Core.Canvas;
using SCP.Core.Cmd;
using SCP.Core.Json;
using SCP.Core.Sculpture;

namespace Senate.Cli;

public static partial class SelfTest
{
    static CheckRow SculptureColorSplitCleanRoom()
    {
        const string name = "雕刻照顏色分材質（split_material／split_render）：🔴 沒寫不變／規則＞這一層 material、底下明寫的蓋不過、繼承的照判、照換色後的顏色／colorHard false／0 格照列／格子不變／🔴 寫錯擋下／none 也宣告（淨室，Tim 2026-12-21）";
        var failures = new List<string>();
        var readings = new List<string>();
        void Check(bool value, string why) { if (!value) failures.Add(why); }
        var original = SenateSculptureRewards.Factory;
        try
        {
            using var room = new SculptRoom();
            string Out(string f) => Path.Combine(room.Root, f).Replace('\\', '/');
            Directory.CreateDirectory(Path.Combine(room.Letters, "p", "profile"));
            SCP_CanvasGatewayHost.Factory = _ => new SculptProbeGateway { Vouchers = 10 };
            SenateSculptureRewards.Factory = _ => new SculptCommissionProbe();
            SCP_SculptRenderers.Register(new SculptProbeRenderer());
            bool Create(string id, string size) => room.Run(("op", "work"), ("sub", "create"), ("persona", "p"), ("id", id), ("title", "作品" + id), ("size", size),
                ("commission", "分色 " + id), ("commission_ref", "user:split:" + id), ("account", "acct")).ExitCode == 0;
            bool Cell(string id, int x, int color)
                => room.Run(("op", "box"), ("work", id), ("persona", "p"), ("x1", x.ToString()), ("x2", x.ToString()), ("y1", "0"), ("y2", "0"), ("z1", "0"), ("z2", "0"), ("color", color.ToString())).ExitCode == 0;
            bool Link(string work, string nm, string src, string at, string recolor = "")
            {
                var a = new List<(string, string)> { ("op", "work"), ("sub", "link"), ("work", work), ("persona", "p"), ("name", nm), ("source_work", src), ("at", at) };
                if (recolor.Length > 0) a.Add(("recolor", recolor));
                return room.Run(a.ToArray()).ExitCode == 0;
            }
            SCP_CmdResult Meta(string work, string nm, string meta)
                => room.Run(("op", "work"), ("sub", "meta"), ("work", work), ("persona", "p"), ("part", "link"), ("name", nm), ("meta", meta));

            // pt 4×1×1：x0、x1 色 36（黑）、x2 色 146（灰）、x3 色 10
            Check(Create("host", "24") && Create("pt", "4,1,1") && Create("midT", "4,1,1") && Create("midN", "4,1,1"), "四件作品建立");
            Check(Cell("pt", 0, 36) && Cell("pt", 1, 36) && Cell("pt", 2, 146) && Cell("pt", 3, 10), "pt 的格");
            Check(Link("midT", "inner", "pt", "0,0,0") && Link("midN", "inner", "pt", "0,0,0"), "midT、midN ← inner（pt）");
            // a y0：split 36 混合、146 鐵、其他 pine；b y2：沒寫；c y4 → midT：split 36 鐵（inner 明寫 teak ⇒ 蓋不過）；
            // d y6 → midN：split 36 鐵（inner 沒寫 ⇒ 判到）；e y8：recolor 36→50、split 50 玻璃＋36 銅（0 格）；f y10：split_render 146 smooth
            Check(Link("host", "a", "pt", "0,0,0") && Link("host", "b", "pt", "0,2,0") && Link("host", "c", "midT", "0,4,0") && Link("host", "d", "midN", "0,6,0")
                  && Link("host", "e", "pt", "0,8,0", "36:50") && Link("host", "f", "pt", "0,10,0"), "host 的六條關聯");

            SCP_JsonData? Export(string f, out List<(int X, int Y, int Z, int Color)> oVox, out SCP_CmdResult oR)
            {
                oVox = new List<(int, int, int, int)>();
                oR = room.Run(("op", "export"), ("format", "vxk"), ("work", "host"), ("out", Out(f)), ("include", "parts,meta"));
                if (oR.ExitCode != 0 || !File.Exists(Out(f))) { failures.Add("匯出 " + f + "：" + SculptRoom.All(oR)); return null; }
                var (h, v) = SCP_SculptVxk.Unpack(File.ReadAllBytes(Out(f)));
                oVox = v;
                return h;
            }
            Dictionary<(int, int, int), string> Decode(SCP_JsonData h, SCP_JsonData J, List<(int X, int Y, int Z, int Color)> vox)
            {
                var ids = new List<string> { "" };
                if (J["ids"].Exists) foreach (SCP_JsonData x in J["ids"]) ids.Add(x.AsString());
                long sx = h["size"][0].AsLong(), sy = h["size"][1].AsLong();
                var byLin = new Dictionary<long, int>();
                long prev = 0;
                var runs = new List<long>();
                if (J["runs"].Exists) foreach (SCP_JsonData x in J["runs"]) runs.Add(x.AsLong());
                for (int i = 0; i + 2 < runs.Count; i += 3) { long s = prev + runs[i]; for (long L = s; L < s + runs[i + 1]; L++) byLin[L] = (int)runs[i + 2]; prev = s + runs[i + 1]; }
                var d = new Dictionary<(int, int, int), string>();
                foreach (var v in vox) d[(v.X, v.Y, v.Z)] = byLin.TryGetValue(v.X + sx * (v.Y + sy * v.Z), out int m) ? ids[m] : "";
                return d;
            }
            static List<(int, int, int, int)> Sorted(List<(int X, int Y, int Z, int Color)> v) { var s = new List<(int, int, int, int)>(v); s.Sort(); return s; }

            // ── ① 沒寫 ──
            var h0 = Export("before.vxk", out var v0, out _);
            Check(h0 != null && !h0["materials"].Exists, "① 🔴 沒寫 split／material ⇒ 檔頭應沒有 materials");

            // ── ② ③ 寫了 ──
            Check(Meta("midT", "inner", "{\"material\":\"teak\"}").ExitCode == 0, "midT 的 inner 明寫 teak");
            Check(Meta("host", "a", "{\"material\":\"pine\",\"split_material\":\"36=iron*0.5+oak*0.5; 146=iron\"}").ExitCode == 0, "a 寫 split＋material");
            Check(Meta("host", "c", "{\"split_material\":\"36=iron\"}").ExitCode == 0 && Meta("host", "d", "{\"split_material\":\"36=iron\"}").ExitCode == 0, "c、d 寫 split");
            Check(Meta("host", "e", "{\"split_material\":\"50=glass;36=copper_sheath\"}").ExitCode == 0, "e 寫 split（照換色後）");
            Check(Meta("host", "f", "{\"split_render\":\"146=smooth\"}").ExitCode == 0, "f 寫 split_render");
            var h1 = Export("after.vxk", out var v1, out var r1);
            if (h1 != null && h0 != null)
            {
                var M = h1["materials"];
                Check(M.Exists && M["colorHard"].Exists && M["colorHard"].AsBool() == false, "② 檔頭 materials.colorHard 應是 false");
                var got = Decode(h1, M, v1);
                var want = new Dictionary<(int, int, int), string>
                {
                    [(0, 0, 0)] = "iron*0.5+oak*0.5", [(1, 0, 0)] = "iron*0.5+oak*0.5", [(2, 0, 0)] = "iron", [(3, 0, 0)] = "pine",
                    [(0, 2, 0)] = "", [(1, 2, 0)] = "", [(2, 2, 0)] = "", [(3, 2, 0)] = "",
                    [(0, 4, 0)] = "teak", [(1, 4, 0)] = "teak", [(2, 4, 0)] = "teak", [(3, 4, 0)] = "teak",
                    [(0, 6, 0)] = "iron", [(1, 6, 0)] = "iron", [(2, 6, 0)] = "", [(3, 6, 0)] = "",
                    [(0, 8, 0)] = "glass", [(1, 8, 0)] = "glass", [(2, 8, 0)] = "", [(3, 8, 0)] = "",
                    [(0, 10, 0)] = "", [(1, 10, 0)] = "", [(2, 10, 0)] = "", [(3, 10, 0)] = "",
                };
                int bad = 0;
                foreach (var kv in want)
                {
                    string g = got.TryGetValue(kv.Key, out string? s) ? s : "（沒有格）";
                    if (g != kv.Value) { bad++; if (bad <= 4) failures.Add($"② {kv.Key}：材質 `{g}`，該是 `{kv.Value}`"); }
                }
                Check(bad == 0 && got.Count == want.Count, $"② 逐格材質（錯 {bad}／{want.Count}、格數 {got.Count}）");
                var ren = Decode(h1, h1["render"], v1);
                int rs = ren.Count(kv => kv.Value == "smooth");
                Check(h1["render"].Exists && rs == 1 && ren[(2, 10, 0)] == "smooth", "③ split_render：只有 f 的 146 那格 smooth：" + rs);
                Check(SculptRoom.V(r1, "vxk_split_voxels") == "8" && SculptRoom.V(r1, "vxk_split_zero") == "2",
                      "② 讀數：規則抓到 8 格（a 3、d 2、e 2、f 1；c 被 inner 的 teak 蓋過不算）、0 格的規則 2 條（e 的 36：換色後沒有 36；c 的 36：被 inner 明寫的 teak 整個蓋過 ⇒ 讀數看得出規則被蓋掉）：" + SculptRoom.V(r1, "vxk_split_voxels") + "／" + SculptRoom.V(r1, "vxk_split_zero"));
                Check(SculptRoom.All(r1).Contains("⚠ 沒抓到"), "② 0 格的規則在讀數裡打 ⚠");
                Check(Sorted(v0).SequenceEqual(Sorted(v1)) && h0["checksum"].AsLong() == h1["checksum"].AsLong(), "④ 格子那一段跟沒寫時逐格相同");
                readings.Add("split 抓到 " + SculptRoom.V(r1, "vxk_split_voxels") + " 格、0 格規則 " + SculptRoom.V(r1, "vxk_split_zero") + " 條；colorHard false");

                // ── ⑦ 觀測頁的分開畫（每個節點一份來源，不經過組裝器）：有 split 的節點逐格判平滑＋反光，跟組裝器同一套 ──
                var mats = SCP_SculptMaterials.Parse(SCP_JsonData.Parse("{\"schema\":1,\"list\":{\"iron\":{\"name\":\"鐵\",\"metal\":1,\"rough\":0.3,\"smooth\":true},"
                    + "\"oak\":{\"name\":\"橡\",\"metal\":0,\"rough\":0.8},\"glass\":{\"name\":\"玻璃\",\"metal\":0,\"rough\":0.06}}}"), "selftest");
                var store = new SCP_SculptWorks(new SCP.Core.Paths.SCP_DataRoot(room.Data));
                var parts = new SCP_SculptParts();
                parts.AddLinks(store, SCP_SculptLinks.Tree(store, "host"), false, mats);
                int Sm(string iPath)
                {
                    var inst = parts.Instances.Find(i => i.Path == iPath);
                    if (inst == null) return -1;
                    var sf = parts.Sources[inst.Source].Surface;
                    return sf == null ? 0 : sf.All ? 99 : sf.Smooth.Count;
                }
                string aSm = $"a {Sm("a")}、b {Sm("b")}、c/inner {Sm("c/inner")}、d/inner {Sm("d/inner")}、e {Sm("e")}、f {Sm("f")}";
                Check(Sm("a") == 3 && Sm("b") == 0 && Sm("c/inner") == 0 && Sm("d/inner") == 2 && Sm("e") == 0 && Sm("f") == 1,
                      "⑦ 觀測頁逐格平滑：a 3（兩格鐵混木＋一格鐵）、b 0、c/inner 0（teak 蓋過）、d/inner 2（上一層的規則判到）、e 0（玻璃不平滑）、f 1（render）：" + aSm);
                readings.Add("觀測頁 " + aSm);
            }

            // ── ⑤ 寫錯的擋下 ──
            string Links() => File.ReadAllText(room.Sculpt + "/works/host/links.json");
            bool Blocked(string meta, string why)
            {
                string before = File.Exists(room.Sculpt + "/works/host/links.json") ? Links() : "";
                var r = Meta("host", "b", meta);
                bool ok = r.ExitCode == 2 && (before.Length == 0 || before == Links());
                if (!ok) failures.Add("⑤ 🔴 " + why + " 應擋下、未寫入：exit " + r.ExitCode + " " + SculptRoom.All(r));
                return ok;
            }
            Blocked("{\"split_material\":\"36=iron*0.6+oak*0.6\"}", "比例加起來 1.2");
            Blocked("{\"split_material\":\"300=iron\"}", "色號 300");
            Blocked("{\"split_material\":5}", "值是數字");
            Blocked("{\"split_render\":\"36=shiny\"}", "render 不是 smooth｜voxel");
            Blocked("{\"split_material\":\"36,36=iron\"}", "同一個色號兩次");

            // ── ⑥ none ──
            foreach (string l in new[] { "a", "c", "d", "e", "f" }) Check(Meta("host", l, "none").ExitCode == 0, "清掉 " + l);
            Check(Meta("midT", "inner", "none").ExitCode == 0, "清掉 midT 的 inner");
            Check(Meta("host", "b", "{\"split_material\":\"none\"}").ExitCode == 0, "b 只寫 none");
            var h2 = Export("none.vxk", out _, out _);
            Check(h2 != null && h2["materials"].Exists && h2["materials"]["colorHard"].Exists && h2["materials"]["colorHard"].AsBool() == false && h2["materials"]["ids"].Count == 0,
                  "⑥ 只寫 none ⇒ 空的 materials、colorHard false");
            Check(h2 != null && !h2["render"].Exists, "⑥ 沒有 render");

            return new CheckRow(name, failures.Count == 0 ? string.Join("；", readings) : string.Join("；", failures), failures.Count == 0 ? CheckResult.Pass : CheckResult.Fail);
        }
        catch (Exception e) { return new CheckRow(name, "例外：" + e, CheckResult.Fail); }
        finally { SenateSculptureRewards.Factory = original; }
    }
}
