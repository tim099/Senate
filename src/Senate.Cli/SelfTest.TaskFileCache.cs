// 區塊職責：任務單快取（SCP_TaskFileCache）的淨室 —— 沒變的不重讀、變了一定重讀、刪掉的不留、壞欄位每次都出聲。
#nullable enable
using SCP.Core.Tasks;

namespace Senate.Cli;

public static partial class SelfTest
{
    static CheckRow TaskFileCacheCleanRoom()
    {
        const string aName = "任務單快取：沒變才沿用（淨室）";
        string aTmp = Path.Combine(Path.GetTempPath(), "senate_taskcache_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var aRoot = new SCP.Core.Paths.SCP_DataRoot(aTmp);
            var aFail = new List<string>();
            void Expect(bool c, string what) { if (!c) aFail.Add(what); }
            void Op(string op, params (string k, string v)[] kv) => SCP_TaskOps.Run(aRoot, op, "Template", kv.ToDictionary(x => x.k, x => x.v));
            for (int i = 1; i <= 40; i++) Op("create", ("title", "單" + i), ("criteria", "- [ ] a"));
            var aCache = new SCP_TaskFileCache();
            var aWarn = new List<string>();
            List<SCP_TaskEntry> Load() { aWarn.Clear(); return SCP_TaskIO.LoadAll(aRoot, aWarn.Add, aCache); }

            List<SCP_TaskEntry> a = Load(), b = Load();
            Expect(a.Count == 40 && a.Select(e => e.index).SequenceEqual(Enumerable.Range(1, 40)), "沒讀到 40 張或沒照單號排");
            Expect(a.Zip(b).All(x => ReferenceEquals(x.First, x.Second)), "沒變的單又讀了一次");

            Op("comment", ("index", "7"), ("body", "多一則留言"));
            List<SCP_TaskEntry> c = Load();
            Expect(c[6].comments.Count == 1 && c[6].comments[0].body == "多一則留言", "留言之後讀到舊的");
            Expect(c.Where((e, i) => !ReferenceEquals(e, b[i])).Count() == 1, "只動一張，卻重讀了別張");

            // 大小一樣、只有時間變 ⇒ 也要重讀；反向對照：連時間也搬回去 ⇒ 真的是照這兩個在認
            string p = SCP_TaskIO.TaskPath(aRoot, 9), t = File.ReadAllText(p);
            DateTime aOld = File.GetLastWriteTimeUtc(p);
            File.WriteAllText(p, t.Replace("title: 單9", "title: 雙9")); File.SetLastWriteTimeUtc(p, aOld.AddSeconds(1));
            Expect(Load()[8].title == "雙9", "同樣大小、時間變了，卻沿用舊的");
            File.WriteAllText(p, t); File.SetLastWriteTimeUtc(p, aOld.AddSeconds(1));
            Expect(Load()[8].title == "雙9", "反向對照：大小與時間都沒變還是重讀了 ⇒ 快取沒有在用");
            aCache.Clear();
            Expect(Load()[8].title == "單9", "Clear 之後還是舊的");

            // 壞欄位：第二次從快取拿也要出聲
            File.WriteAllText(p, t.Replace("status: todo", "status: all"));
            Load(); int n1 = aWarn.Count; Load();
            Expect(n1 > 0 && aWarn.Count == n1, $"壞欄位出聲次數不一樣（{n1}／{aWarn.Count}）");
            File.Delete(p);
            Expect(Load().Count == 39, "刪掉的單還在");
            return aFail.Count == 0
                ? new CheckRow(aName, "40 張：沒變不重讀、留言後只重讀 1 張、刪除與壞欄位都對", CheckResult.Pass)
                : new CheckRow(aName, string.Join("；", aFail), CheckResult.Fail);
        }
        catch (Exception ex) { return new CheckRow(aName, ex.GetType().Name + "：" + ex.Message, CheckResult.Fail); }
        finally { try { Directory.Delete(aTmp, true); } catch (Exception) { } }
    }
}
