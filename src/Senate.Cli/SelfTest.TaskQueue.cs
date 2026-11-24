// 區塊職責：任務後台頁的**排隊＋推送線**淨室（Tim 2026-11-24「結單&其他操作會跑有點久 讓其他操作進入 Queue」
//           「push ⇒ 發酒館部分應該可以並行(不需要等上一筆跑完)」）——
//           ① 寫入還在跑時再按 ⇒ 排進佇列（不再是「前一筆還沒完 ⇒ 這次沒有動作」）；同一個動作連點兩下只排一筆；
//           ② 第一筆寫完 ⇒ 第二筆開始寫，**同時**推送線開始推第一筆、發它的通知（兩邊真的同時在裡面）；
//           ③ 推送線一次只跑一輪：第二筆在第一輪推送中寫完 ⇒ 等第一輪結束才開第二輪，第二輪只帶第二筆的通知；
//           ④ 會重畫的宿主送出的每一筆都帶 push=later、pull_every；照順序寫、單子最後的狀態是最後一筆的。
// 物理意義：換掉頁面的寫入那一步（TaskDispatch：卡在閘門上、再呼叫寫入端本體 SCP_TaskOps，落檔是真的）
//           與推送線那一步（TaskTail：卡在另一個閘門上，不推遠端、不發酒館）；閘門由本淨室一格一格放。
#nullable enable
using System.Collections.Concurrent;
using System.Diagnostics;
using SCP.Core.Cmd;
using SCP.Core.Gui;
using SCP.Core.Tasks;
using Senate.Cli.Pages;

namespace Senate.Cli;

public static partial class SelfTest
{
    static CheckRow TaskQueueCleanRoom()
    {
        const string aName = "任務後台頁排隊＋推送線並行（淨室）";
        string aTmp = Path.Combine(Path.GetTempPath(), "senate_taskqueue_" + Guid.NewGuid().ToString("N")[..8]);
        bool aSavedRedraw = SCP_GuiHost.RedrawsContinuously;
        var aWriteGate = new SemaphoreSlim(0);
        var aTailGate = new SemaphoreSlim(0);
        try
        {
            string aCfgDir = Path.Combine(aTmp, "SenateData", "config");
            Directory.CreateDirectory(aCfgDir);
            string aData = aTmp.Replace(Path.DirectorySeparatorChar, '/') + "/AgentCommands";
            Directory.CreateDirectory(aData);
            File.WriteAllText(Path.Combine(aCfgDir, "senate.local.json"),
                "{\n  \"schemaVersion\": 1,\n  \"paths\": {\n    \"agentCommandsRoot\": \"" + aData + "\"\n  }\n}\n");
            var aRoot = new SCP.Core.Paths.SCP_DataRoot(aData);
            var aFail = new List<string>();
            void Expect(bool c, string what) { if (!c) aFail.Add(what); }
            Expect(SCP_TaskOps.Run(aRoot, "create", "erina", new Dictionary<string, string> { ["title"] = "排隊", ["criteria"] = "- [ ] a" }).Index == 1, "create 1 沒拿到 1 號");

            var aSent = new ConcurrentQueue<Dictionary<string, string>>();
            var aTails = new ConcurrentQueue<List<string>>();
            int aWritesDone = 0;
            SCP_GuiHost.RedrawsContinuously = true;
            var aPage = new TaskManagerPage(new SenateModel(aTmp))
            {
                TaskDispatch = a =>
                {
                    aSent.Enqueue(new Dictionary<string, string>(a));
                    if (!aWriteGate.Wait(15_000)) return new SCP_CmdResult { ExitCode = 7, Lines = { "閘門等太久" } };
                    var d = new Dictionary<string, string>(a); string op = d["op"], who = d["persona"];
                    foreach (string k in new[] { "op", "persona", "data_root", "push", "pull_every" }) d.Remove(k);
                    SCP_TaskOpResult r = SCP_TaskOps.Run(aRoot, op, who, d);
                    var o = new SCP_CmdResult { ExitCode = r.ExitCode, Lines = { r.Headline } };
                    o.Values.Add(new("push_deferred", "1"));
                    o.Values.Add(new("notify_deferred", "1"));
                    o.Values.Add(new("notices_json", "[{\"kind\":\"status\",\"task\":\"TASK-0001\",\"body\":\"" + a.GetValueOrDefault("status", "") + "\"}]"));
                    Interlocked.Increment(ref aWritesDone);
                    return o;
                },
                TaskTail = (root, who, n) =>
                {
                    aTails.Enqueue(n.Select(x => x.Json).ToList());
                    aTailGate.Wait(15_000);
                    return new List<string> { "推送：淨室假推（" + n.Count + " 則）" };
                },
            };
            aPage.OnPush();
            var aFields = new Dictionary<string, string>();
            var aFolds = new Dictionary<string, bool>();
            SCP_Ui Draw(string? iClick = null)
            {
                var aIn = new SCP_GuiInput { ClickedId = iClick };
                foreach (var kv in aFields) aIn.Fields[kv.Key] = kv.Value;
                foreach (var kv in aFolds) aIn.Folds[kv.Key] = kv.Value;
                var u = new SCP_Ui(aIn);
                aPage.Draw(u);
                foreach (var kv in u.FieldWrites) aFields[kv.Key] = kv.Value;
                return u;
            }
            List<SCP_GuiNode> Nodes(SCP_Ui u)
            {
                var L = new List<SCP_GuiNode>();
                void W(SCP_GuiNode x) { L.Add(x); foreach (SCP_GuiNode c in x.Children) W(c); }
                W(u.Root);
                return L;
            }
            string Text(SCP_Ui u) => SCP_GuiTextRenderer.Render(u.Root, 400);
            bool Until(Func<bool> c, int ms = 8000)
            {
                var sw = Stopwatch.StartNew();
                while (!c()) { if (sw.ElapsedMilliseconds > ms) return false; Thread.Sleep(10); Draw(); }
                return true;
            }

            SCP_Ui g = Draw();
            SCP_GuiNode? aItem = Nodes(g).FirstOrDefault(x => x.Kind == SCP_GuiNodeKind.Box && x.Text.StartsWith("TASK-0001", StringComparison.Ordinal));
            Expect(aItem != null, "畫面上找不到 TASK-0001");
            if (aItem != null) aFolds[aItem.Id] = true;
            g = Draw();
            string? Btn(SCP_Ui u, string iStatus) => Nodes(u).FirstOrDefault(x => x.Kind == SCP_GuiNodeKind.Button && x.Id.EndsWith($"/{iStatus}/1", StringComparison.Ordinal))?.Id;

            // ① 按 in_progress（開始寫、卡在閘門）⇒ 再按 in_review ⇒ 排隊；連點第二下 ⇒ 不重排
            string? aB1 = Btn(g, "in_progress"), aB2 = Btn(g, "in_review");
            Expect(aB1 != null && aB2 != null, "找不到「改為 in_progress／in_review」按鈕");
            if (aB1 == null || aB2 == null) return new CheckRow(aName, string.Join("；", aFail), CheckResult.Fail);
            Draw(aB1);
            Expect(Until(() => aSent.Count == 1), "第一筆沒開始寫");
            g = Draw(aB2);
            g = Draw(aB2);
            g = Draw();
            string t1 = Text(g);
            Expect(t1.Contains("排隊 1 筆", StringComparison.Ordinal), "第二筆沒排進佇列（畫面沒有「排隊 1 筆」）");
            Expect(t1.Contains("已經在跑或在排了", StringComparison.Ordinal), "同一個動作連點兩下沒擋（沒有「已經在跑或在排了」）");
            Expect(!t1.Contains("這次沒有動作", StringComparison.Ordinal), "還是舊的「前一筆還沒完 ⇒ 這次沒有動作」");

            // ② 放第一筆 ⇒ 第二筆開始寫（卡在閘門），同時推送線開始推第一筆（卡在它的閘門）⇒ 兩邊同時在裡面
            aWriteGate.Release();
            bool aBoth = Until(() => aSent.Count == 2 && aTails.Count == 1);
            Expect(aBoth && Volatile.Read(ref aWritesDone) == 1, $"推送線沒有跟第二筆寫入並行：寫入進場 {aSent.Count}、寫完 {aWritesDone}、推送線進場 {aTails.Count}");
            List<string>? aT1 = aTails.FirstOrDefault();
            Expect(aT1 != null && aT1.Count == 1 && aT1[0].Contains("in_progress", StringComparison.Ordinal), $"第一輪推送帶的通知不對：{string.Join(" | ", aT1 ?? new List<string>())}");

            // ③ 放第二筆（第一輪推送還卡著）⇒ 寫完了也不開第二輪；放掉第一輪 ⇒ 第二輪只帶第二筆的通知
            aWriteGate.Release();
            Expect(Until(() => Volatile.Read(ref aWritesDone) == 2), "第二筆沒寫完");
            Thread.Sleep(100); Draw(); Draw();
            Expect(aTails.Count == 1, $"第一輪推送還沒結束就開了第二輪（{aTails.Count}）");
            aTailGate.Release();
            Expect(Until(() => aTails.Count == 2), "第一輪結束後沒開第二輪");
            List<string> aT2 = aTails.Skip(1).FirstOrDefault() ?? new List<string>();
            Expect(aT2.Count == 1 && aT2[0].Contains("in_review", StringComparison.Ordinal), $"第二輪推送帶的通知不對：{string.Join(" | ", aT2)}");
            aTailGate.Release();
            Expect(Until(() => !Text(Draw()).Contains("推送與酒館通知", StringComparison.Ordinal)), "推送線一直沒跑完");
            g = Draw();
            string t2 = Text(g);
            Expect(t2.Contains("推送：淨室假推（1 則）", StringComparison.Ordinal), "推送線的結果沒印在畫面上");

            // ④ 參數與順序、落檔
            var aAll = aSent.ToList();
            Expect(aAll.Count == 2 && aAll.All(a => a.GetValueOrDefault("push") == "later" && a.GetValueOrDefault("pull_every") == "60"),
                "會重畫的宿主送出的沒帶 push=later／pull_every=60：" + string.Join(" | ", aAll.Select(a => string.Join(",", a.Select(kv => kv.Key + "=" + kv.Value)))));
            Expect(aAll.Select(a => a.GetValueOrDefault("status")).SequenceEqual(new[] { "in_progress", "in_review" }), "寫入順序不是照按的順序");
            Expect(SCP_TaskIO.Find(aRoot, 1)?.status == SCP_TaskStatus.in_review, $"單子最後的狀態不是 in_review（{SCP_TaskIO.Find(aRoot, 1)?.status}）");

            return new CheckRow(aName,
                aFail.Count == 0 ? "寫入中再按 ⇒ 排隊、連點不重排／第二筆寫入與第一輪推送同時在跑／推送一次一輪、通知跟著自己那批／帶 push=later＋pull_every、照順序落檔 全對"
                                 : string.Join("；", aFail),
                aFail.Count == 0 ? CheckResult.Pass : CheckResult.Fail);
        }
        catch (Exception e) { return new CheckRow(aName, "炸了：" + e.GetType().Name + ": " + e.Message, CheckResult.Fail); }
        finally
        {
            SCP_GuiHost.RedrawsContinuously = aSavedRedraw;
            aWriteGate.Release(10); aTailGate.Release(10);
            try { if (Directory.Exists(aTmp)) Directory.Delete(aTmp, true); } catch { }
        }
    }
}
