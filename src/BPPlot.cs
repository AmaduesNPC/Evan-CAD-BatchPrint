using System.Linq;
// Evan.cs — AutoCAD 批量打印 MVP（原创实现）
// 功能：识别模型空间图框（图块/闭合多段线），按打印比例自动匹配纸张，
//       逐框输出 PDF（DWG To PDF.pc3，精确比例，居中）。
// 命令：EVANPLOT      交互式：手选图框 → 输入比例 → 输入输出目录
//       EVANPLOTAUTO  脚本/自动化：自动识别全部图框，比例取 USERS1，输出目录取 USERS2
// 目标平台：AutoCAD 2021~2024（.NET Framework 4.8），本机 AutoCAD 2023 验证
// 无任何硬件指纹采集、无网络访问。
//
// v0.6 修复（2026-09）：
//   1. CropPdf 支持旋转页（rot=90）：竖版图框不再被裁切错位（先按 EVAN_KEEP_ORIG=1
//      实测中间 PDF 形态后定稿变换）
//   2. 图框收集只认模型空间实体（OwnerId 校验），布局页签/跨布局选择不再产生幽灵图框
//   3. 比例解析防溢出（TryParse）；非标准比例（1:150/250/500/1000 等）改用
//      SetCustomPrintScale，去掉 1000 → 1000:1 的错误枚举映射
//   4. 未保存图纸默认输出目录回退到"我的文档"；设备探测/建目录异常就地报错
//   5. 负留白与"纸张小于内容"时不再进入裁切阶段（语义与文档一致）
//   6. 加载即出图（USERS2 触发）仅 accoreconsole 生效，GUI 下 NETLOAD 不再误触发
//   7. config.json 换成正规迷你 JSON 解析器（值含逗号/转义不再解析错乱）
//   8. 对话框：提交前 EndEdit；勾选列单击即切换；DPI 自适应；预览含留白
//   9. 出图失败的页 CSV 记 FAIL；合并跳过缺失页并报出真实原因
//  10. 空窗判定自动模式下排除图框自身；剔除包含框有提示；CSV 按序号排序；
//      文件名处理 Windows 保留名与尾部点；纸张统计按真实图幅折算
//  11. 性能：模型空间实体外接框一次性缓存（可见性检查与 EVANSPLIT 共用）

using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.PlottingServices;
using Autodesk.AutoCAD.Runtime;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using PdfSharp.Drawing;

namespace Evan
{
    // 加载入口：脚本模式下（USERS2 已设）加载即出图，绕开控制台命令注册限制
    public class App : Autodesk.AutoCAD.Runtime.IExtensionApplication
    {
        public void Initialize()
        {
            if (!string.Equals(Process.GetCurrentProcess().ProcessName,"accoreconsole",StringComparison.OrdinalIgnoreCase))
                BpMenu.Install();
        }
        public void Terminate() { }
    }

    public class FrameInfo
    {
        public double MinX, MinY, MaxX, MaxY;
        public string Number;     // 图号
        public string Title;      // 图名
        public int Scale;         // 图框内比例分母；0 = 使用全局比例
        public string NameOverride; // 对话框指定的文件名（优先于模板）
        public ObjectId SourceId; // 图框实体（空窗检查时按模式排除自身）
        public string FixedPaper; public string CanonicalPaper; public string ForceOrientation; public bool? UseLineweights; public int FrameRank; public bool FromAuto;     // 自动识别的图框（空窗判定排除图框自身；手选图框自身即内容）
        public FrameEvidence Evidence; public bool UserConfirmed;
        public double AreaX { get { return (MaxX - MinX) * (MaxY - MinY); } }
    }

    // 模型空间实体外接框缓存（可见性检查 / EVANSPLIT 共用，避免逐框全量重算 GeometricExtents）
    public class EntBox
    {
        public ObjectId Id;
        public double MinX, MinY, MaxX, MaxY;
    }

    public class Media
    {
        public string CanonicalName;
        public double W, H;
    }

    // ---------- 开放式配置（%APPDATA%\Evan\config.json，UTF-8）----------
    public class BPConfig
    {
        public List<string> FrameBlocks = new List<string>();   // 学习到的图框块名（自动识别白名单）
        public List<string> NumberTags = new List<string>();    // 图号属性标签
        public List<string> NameTags = new List<string>();      // 图名属性标签
        public List<string> ScaleTags = new List<string>();     // 比例属性标签
        public List<string> RevTags = new List<string>();       // 版次属性标签
        public List<string> DateTags = new List<string>();      // 日期属性标签
        public string FileTemplate = "{图号}_{图名}";
        public double MinPolylineSide = 15000;   // 自动模式多段线图框最短边（图形单位），过滤小矩形误判；0=关闭

        public bool HasTemplate { get { return FileTemplate != null && FileTemplate.Length > 0; } }

        public static string FilePath()
        {
            string d = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Evan");
            Directory.CreateDirectory(d);
            return Path.Combine(d, "config.json");
        }

        public static BPConfig Load()
        {
            BPConfig c = new BPConfig();
            try
            {
                string p = FilePath();
                if (!File.Exists(p)) return c;
                string s = File.ReadAllText(p);
                Dictionary<string, object> map;
                if (!JsonParseObject(s, out map)) return c;   // 解析失败保持默认（坏配置静默回退）
                FillList(map, "frameBlocks", c.FrameBlocks);
                FillList(map, "numberTags", c.NumberTags);
                FillList(map, "nameTags", c.NameTags);
                FillList(map, "scaleTags", c.ScaleTags);
                FillList(map, "revTags", c.RevTags);
                FillList(map, "dateTags", c.DateTags);
                object v;
                if (map.TryGetValue("fileTemplate", out v) && v is string) c.FileTemplate = (string)v;
                if (map.TryGetValue("minPolylineSide", out v) && v is double) c.MinPolylineSide = (double)v;
            }
            catch { }
            return c;
        }

        public void Save()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append("  \"frameBlocks\": ").Append(WriteList(FrameBlocks)).Append(",\n");
            sb.Append("  \"numberTags\": ").Append(WriteList(NumberTags)).Append(",\n");
            sb.Append("  \"nameTags\": ").Append(WriteList(NameTags)).Append(",\n");
            sb.Append("  \"scaleTags\": ").Append(WriteList(ScaleTags)).Append(",\n");
            sb.Append("  \"revTags\": ").Append(WriteList(RevTags)).Append(",\n");
            sb.Append("  \"dateTags\": ").Append(WriteList(DateTags)).Append(",\n");
            sb.Append("  \"minPolylineSide\": ").Append(MinPolylineSide.ToString(CultureInfo.InvariantCulture)).Append(",\n");
            sb.Append("  \"fileTemplate\": \"").Append(Escape(FileTemplate)).Append("\"\n}\n");
            File.WriteAllText(FilePath(), sb.ToString(), Encoding.UTF8);
        }

        static void FillList(Dictionary<string, object> map, string key, List<string> target)
        {
            object v;
            if (!map.TryGetValue(key, out v)) return;
            List<string> list = v as List<string>;
            if (list == null) return;
            target.Clear();
            target.AddRange(list);
        }

        // ---------- 迷你 JSON 解析（仅支持本配置子集：对象 / 字符串数组 / 数值 / 字符串） ----------
        // 正规 tokenizer 实现，替代原正则方案：值中含逗号、引号转义、换行均不再解析错乱
        static int JsonSkipWs(string s, int i)
        {
            while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n')) i++;
            return i;
        }

        static int JsonParseString(string s, int i, out string val)
        {
            val = null;
            i = JsonSkipWs(s, i);
            if (i >= s.Length || s[i] != '"') return -1;
            StringBuilder sb = new StringBuilder();
            i++;
            while (i < s.Length)
            {
                char c = s[i];
                if (c == '\\')
                {
                    if (i + 1 >= s.Length) return -1;
                    char e = s[i + 1];
                    if (e == '"') sb.Append('"');
                    else if (e == '\\') sb.Append('\\');
                    else if (e == '/') sb.Append('/');
                    else if (e == 'n') sb.Append('\n');
                    else if (e == 't') sb.Append('\t');
                    else if (e == 'r') sb.Append('\r');
                    else if (e == 'b') sb.Append('\b');
                    else if (e == 'f') sb.Append('\f');
                    else if (e == 'u' && i + 5 < s.Length)
                    {
                        int code;
                        if (!int.TryParse(s.Substring(i + 2, 4), NumberStyles.HexNumber,
                            CultureInfo.InvariantCulture, out code)) return -1;
                        sb.Append((char)code);
                        i += 4;
                    }
                    else return -1;
                    i += 2;
                }
                else if (c == '"') { val = sb.ToString(); return i + 1; }
                else { sb.Append(c); i++; }
            }
            return -1;
        }

        public static bool JsonParseObject(string s, out Dictionary<string, object> map)
        {
            map = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            int i = JsonSkipWs(s, 0);
            if (i >= s.Length || s[i] != '{') return false;
            i = JsonSkipWs(s, i + 1);
            if (i < s.Length && s[i] == '}') return true;
            while (true)
            {
                string key;
                int j = JsonParseString(s, i, out key);
                if (j < 0) return false;
                i = JsonSkipWs(s, j);
                if (i >= s.Length || s[i] != ':') return false;
                i = JsonSkipWs(s, i + 1);
                if (i < s.Length && s[i] == '[')
                {
                    List<string> list = new List<string>();
                    i = JsonSkipWs(s, i + 1);
                    while (true)
                    {
                        if (i < s.Length && s[i] == ']') { i++; break; }
                        string item;
                        int k = JsonParseString(s, i, out item);
                        if (k < 0) return false;
                        list.Add(item);
                        i = JsonSkipWs(s, k);
                        if (i < s.Length && s[i] == ',') { i = JsonSkipWs(s, i + 1); continue; }
                        if (i < s.Length && s[i] == ']') { i++; break; }
                        return false;
                    }
                    map[key] = list;
                }
                else if (i < s.Length && s[i] == '"')
                {
                    string v;
                    int k = JsonParseString(s, i, out v);
                    if (k < 0) return false;
                    map[key] = v;
                    i = JsonSkipWs(s, k);
                }
                else
                {
                    int k = i;
                    while (k < s.Length && "-+.0123456789eE".IndexOf(s[k]) >= 0) k++;
                    if (k == i) return false;
                    double d;
                    if (!double.TryParse(s.Substring(i, k - i), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out d)) return false;
                    map[key] = d;
                    i = JsonSkipWs(s, k);
                }
                if (i < s.Length && s[i] == ',') { i = JsonSkipWs(s, i + 1); continue; }
                if (i < s.Length && s[i] == '}') return true;
                return false;
            }
        }

        static string WriteList(List<string> list)
        {
            StringBuilder sb = new StringBuilder("[");
            for (int i = 0; i < list.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append('"').Append(Escape(list[i])).Append('"');
            }
            sb.Append(']');
            return sb.ToString();
        }

        // JSON 字符串转义：引号/反斜杠/控制字符（原实现漏控制字符，模板含换行会写出坏 JSON）
        static string Escape(string s)
        {
            if (s == null) return "";
            StringBuilder sb = new StringBuilder();
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 32) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }
    }

    public class Cmds
    {
        const string DeviceName = "DWG To PDF.pc3";
        const double FitTol = 0.6;        // mm，纸张与图框尺寸的匹配容差
        const int MaxNameLen = 80;        // 输出文件名最大长度

        static BPConfig Cfg = BPConfig.Load();

        [CommandMethod("EVANPAPER",CommandFlags.Modal)]
        public void BpPaper(){PaperPrint(false);}
        [CommandMethod("EVANPAPERWINDOW",CommandFlags.Modal)] public void BpPaperWindow(){PaperPrint(true);}
        void PaperPrint(bool manual){
            Document doc=Application.DocumentManager.MdiActiveDocument;if(doc==null)return;
            Editor ed=doc.Editor;
            if(!string.Equals(LayoutManager.Current.CurrentLayout,"Model",StringComparison.OrdinalIgnoreCase)){ed.WriteMessage("\n请切换到模型空间。");return;}
            List<FrameInfo> frames;
            using(var tr=doc.Database.TransactionManager.StartTransaction()){
                ed.WriteMessage("\n框选要打印到纸张的图框，回车确认：");
                frames=manual?ManualWindows(ed):CollectFrames(ed,doc.Database,tr,false,null,null,BpPreferences.Current,true,true);tr.Commit();
            }
            if(frames.Count==0){ed.WriteMessage("\n未识别有效图框。");return;}
            RunUnified(doc,frames,true,false);
        }

        List<string> LocalStyles(Document doc){
            var styles=new List<string>{PrintStyleRules.None};
            string ext=doc.Database.PlotStyleMode?".ctb":".stb";
            try{
                foreach(string n in PlotSettingsValidator.Current.GetPlotStyleSheetList())
                    if(n.EndsWith(ext,StringComparison.OrdinalIgnoreCase)&&PrintStyleRules.Find(styles,n)==null)styles.Add(n);
            }catch(System.Exception e){doc.Editor.WriteMessage("\n读取打印样式失败："+e.Message);}
            return styles;
        }
        string ResolveStyle(PlotSettingsValidator val,Document doc,string requested,bool mono){
            if(PrintStyleRules.IsNone(requested)||string.IsNullOrWhiteSpace(requested)&&!mono)return null;
            var names=new List<string>();foreach(string n in val.GetPlotStyleSheetList())names.Add(n);
            return PrintStyleRules.Resolve(names,requested,mono,doc.Database.PlotStyleMode);
        }
        void RunUnified(Document doc,List<FrameInfo> frames,bool physical,bool single){
            var ed=doc.Editor;
            var session=new PrintSession(frames,DefaultOutDir(doc.Database,"PDF_OUT"),physical,BpPreferences.Current,PaperPrefs.Load());
            var devices=PaperCatalog.LocalDevices();var styles=LocalStyles(doc);
            using(var original=ed.GetCurrentView()){
                bool changed=false;
                try{
                    while(true){
                        using(var form=new UnifiedPrintForm(session,devices,styles,PaperCatalog.Cached,PaperCatalog.QueryWindows)){
                            using(var marks=new FrameMarks()){
                                form.MarksChanged+=marks.Refresh;form.FocusChanged+=marks.Focus;
                                try{ed.SetImpliedSelection(new ObjectId[0]);}catch{}
                                Application.ShowModalDialog(form);
                            }
                            if(form.DialogResult==System.Windows.Forms.DialogResult.Retry){
                                if(form.ActionName=="preview"&&form.PreviewFrame!=null){
                                    changed=true;try{ZoomFrame(ed,form.PreviewFrame);}catch(System.Exception e){ed.WriteMessage("\n定位失败："+e.Message);}
                                }else if(form.ActionName=="restore"){ed.SetCurrentView(original);changed=false;}
                                else if(form.ActionName=="add"){
                                    if(changed){ed.SetCurrentView(original);changed=false;}
                                    foreach(var f in ManualWindows(ed))session.Add(f,true);
                                    session.Filter="全部类型";session.PaperFilter="全部图幅";
                                }else if(form.ActionName=="learn"){
                                    SaveLearning(ed,form.Selected.Select(r=>r.Frame));
                                }else if(form.ActionName=="reject"){
                                    if(form.PreviewFrame!=null){SaveLearning(ed,new[]{form.PreviewFrame},true);}
                                }else if(form.ActionName=="library")ShowLibrary(ed);
                                continue;
                            }
                            if(form.DialogResult!=System.Windows.Forms.DialogResult.OK)return;
                            if(single&&form.Selected.Count!=1){ed.WriteMessage("\n单张模式请选择一张图框。");continue;}
                            if(changed){ed.SetCurrentView(original);changed=false;}
                            var selected=form.Selected.Select(r=>r.Frame).ToList();
                            foreach(var f in selected){f.UserConfirmed=true;f.CanonicalPaper=null;}
                            try{
                                if(session.Remember){if(session.Physical)form.PaperSettings.Save();else session.PdfPrefs().Apply();}
                            }catch(System.Exception e){ed.WriteMessage("\n打印设置保存失败（本次设置仍生效）："+e.Message);}
                            if(session.Physical){
                                PrintPhysical(doc,selected,form.Jobs,form.PaperSettings);
                            }else{
                                var pref=session.PdfPrefs();
                                foreach(var r in form.Selected){
                                    var f=r.Frame;f.FixedPaper=r.PdfPaper=="按比例选纸"?null:r.PdfPaper;
                                    f.ForceOrientation=pref.Orientation;f.UseLineweights=pref.Lineweights;if(f.Scale<=0)f.Scale=pref.Scale;
                                }
                                PlotFrames2(doc,selected,pref.Scale,session.OutDir,pref.Mono,0,pref.Merge&&selected.Count>1,pref.OpenResult,pref.PdfStyle);
                            }
                            return;
                        }
                    }
                }finally{if(changed)try{ed.SetCurrentView(original);}catch{}}
            }
        }
        void ZoomFrame(Editor ed,FrameInfo f){
            using(var view=ed.GetCurrentView()){
                double ratio=view.Width/Math.Max(view.Height,1e-9);
                double w=f.MaxX-f.MinX,h=f.MaxY-f.MinY;
                if(w<=0||h<=0)return;
                // Model-space top view: drawing frame coordinates are WCS. Restore original on exit.
                view.ViewDirection=Vector3d.ZAxis;view.Target=Point3d.Origin;view.ViewTwist=0;
                view.CenterPoint=new Point2d((f.MinX+f.MaxX)/2,(f.MinY+f.MaxY)/2);
                view.Height=Math.Max(h,w/ratio)*1.20;view.Width=view.Height*ratio;
                ed.SetCurrentView(view);ed.UpdateScreen();
            }
        }

        // Only resolve and measure the requested media at print-time. Never probe every paper.
        List<Media> ResolveDevicePapers(string device,List<PaperJob> jobs){
            var result=new List<Media>();var val=PlotSettingsValidator.Current;
            using(var probe=new PlotSettings(true)){
                val.SetPlotConfigurationName(probe,device,null);
                val.RefreshLists(probe);
                var names=val.GetCanonicalMediaNameList(probe);
                var labels=new List<Tuple<string,string>>();
                foreach(string n in names){string label;try{label=val.GetLocaleMediaName(probe,n);}catch{label=n;}labels.Add(Tuple.Create(n,label));}
                foreach(var job in jobs){
                    var wanted=job.Paper;
                    var exact=labels.FindAll(x=>string.Equals(x.Item1,wanted.Id,StringComparison.OrdinalIgnoreCase)||PaperCatalog.Key(x.Item2)==PaperCatalog.Key(wanted.Label)||PaperCatalog.Key(x.Item1)==PaperCatalog.Key(wanted.Label));
                    if(exact.Count==0&&PaperCatalog.Standard(wanted.Label)!="")exact=labels.FindAll(x=>PaperCatalog.Standard(x.Item2)==PaperCatalog.Standard(wanted.Label));
                    Media found=null;
                    foreach(var match in exact){
                        var existing=result.Find(x=>x.CanonicalName==match.Item1);
                        if(existing!=null&&PaperCatalog.SameSize(existing.W,existing.H,wanted.W,wanted.H)){found=existing;break;}
                        try{val.SetCanonicalMediaName(probe,match.Item1);}catch{continue;}
                        val.SetPlotPaperUnits(probe,PlotPaperUnit.Millimeters);
                        var size=probe.PlotPaperSize;
                        if(!PaperCatalog.SameSize(size.X,size.Y,wanted.W,wanted.H))continue;
                        found=new Media{CanonicalName=match.Item1,W=size.X,H=size.Y};result.Add(found);break;
                    }
                    if(found==null)throw new System.Exception("第 "+(job.Index+1)+" 张：无法确认纸张 "+wanted.Label+"，已停止，未发送打印。请刷新纸张或检查驱动。");
                    job.Paper=new PaperChoice{Id=found.CanonicalName,Label=wanted.Label,W=found.W,H=found.H};
                }
            }
            return result;
        }
        void PrintPhysical(Document doc,List<FrameInfo> frames,List<PaperJob> jobs,PaperPrefs settings,bool validateOnly=false){
            var ed=doc.Editor;object oldBg=null;int submitted=0;
            if(PlotFactory.ProcessPlotState!=ProcessPlotState.NotPlotting){ed.WriteMessage("\nCAD正在打印，请稍后重试。");return;}
            try{
                oldBg=Application.GetSystemVariable("BACKGROUNDPLOT");Application.SetSystemVariable("BACKGROUNDPLOT",0);
                var medias=ResolveDevicePapers(settings.Device,jobs);
                using(var tr=doc.Database.TransactionManager.StartTransaction()){
                    var lay=(Layout)tr.GetObject(LayoutManager.Current.GetLayoutId("Model"),OpenMode.ForRead);
                    var val=PlotSettingsValidator.Current;
                    var infos=new List<PlotInfo>();
                    // Validate every selected page before submitting any physical job.
                    foreach(var job in jobs){
                        var f=frames[job.Index];f.CanonicalPaper=job.Paper.Id;f.ForceOrientation=settings.Direction;f.UseLineweights=settings.Lineweights;
                        string med;double pw,ph,tw,th;int rot;
                        try{infos.Add(BuildPage(val,lay,f,1,medias,doc,ResolveStyle(val,doc,settings.Style,false),0,out med,out pw,out ph,out tw,out th,out rot,settings.Device));}catch(System.Exception ex){throw new System.Exception("第 "+(job.Index+1)+" 张 / "+job.Paper.Label+" / "+settings.Device+"："+ex.Message,ex);}
                    }
                    if(validateOnly){ed.WriteMessage("\n纸张验证通过："+infos.Count+" 张；未发送打印任务。");foreach(var info in infos)info.Dispose();return;}
                    var order=new List<int>();
                    if(settings.Collate){
                        int max=0;foreach(var j in jobs)max=Math.Max(max,j.Copies);
                        for(int c=0;c<max;c++)for(int j=0;j<jobs.Count;j++)if(c<jobs[j].Copies)order.Add(j);
                    }else for(int j=0;j<jobs.Count;j++)for(int c=0;c<jobs[j].Copies;c++)order.Add(j);
                    using(var pe=PlotFactory.CreatePublishEngine()){
                        bool plot=false,document=false;
                        try{
                            pe.BeginPlot(null,null);plot=true;
                            foreach(int j in order){
                                pe.BeginDocument(infos[j],doc.Name,null,1,false,null);document=true;
                                EmitPage(pe,infos[j],true);pe.EndDocument(null);document=false;submitted++;
                                ed.WriteMessage("\n已提交打印 "+submitted+"/"+order.Count);
                            }
                            pe.EndPlot(null);plot=false;
                        }finally{if(document)try{pe.EndDocument(null);}catch{} if(plot)try{pe.EndPlot(null);}catch{}}
                    }
                    tr.Commit();
                }
                ed.WriteMessage("\n实体打印任务已提交："+submitted+" 张；实际出纸请检查打印机。");
            }catch(System.Exception e){ed.WriteMessage("\n实体打印停止：已提交 "+submitted+" 张。"+e.Message);}
            finally{if(oldBg!=null)try{Application.SetSystemVariable("BACKGROUNDPLOT",oldBg);}catch{}}
        }
        [CommandMethod("EVANPLOT",CommandFlags.Modal)]
        public void BpQuick(){QuickPrint(0);}
        [CommandMethod("EVANFRAMETYPE",CommandFlags.Modal)]
        public void BpByType(){QuickPrint(1);}
        [CommandMethod("EVANFULL",CommandFlags.Modal)]
        public void BpWhole(){QuickPrint(2);}
        [CommandMethod("EVANSINGLE",CommandFlags.Modal)]
        public void BpSingle(){QuickPrint(3);}
        [CommandMethod("EVANFAST",CommandFlags.Modal)]
        public void BpFast(){QuickPrint(4);}
        [CommandMethod("EVANWINDOW",CommandFlags.Modal)] public void BpWindow(){QuickPrint(5);}
        [CommandMethod("EVANSETTINGS",CommandFlags.Modal)]
        public void BpSettings(){
            var doc=Application.DocumentManager.MdiActiveDocument;if(doc==null)return;
            using(var form=new BpQuickForm(0,"图纸目录 / PDF_OUT",true,null,LocalStyles(doc))) Application.ShowModalDialog(form);
        }

        void QuickPrint(int mode){
            Document doc=Application.DocumentManager.MdiActiveDocument;
            if(doc==null)return;
            if(!string.Equals(LayoutManager.Current.CurrentLayout,"Model",StringComparison.OrdinalIgnoreCase)){doc.Editor.WriteMessage("\n请切换到模型空间使用图框批打。\n");return;}
            string matchBlock=null,matchLayer=null;
            List<FrameInfo> frames;
            var ed=doc.Editor;
            var prefs=BpPreferences.Current;
            if(mode==1){
                var opt=new PromptEntityOptions("\n请点选一个标准图框块或闭合矩形：");
                opt.SetRejectMessage("\n请选择图框块或闭合多段线。");
                opt.AddAllowedClass(typeof(BlockReference),true);opt.AddAllowedClass(typeof(Polyline),true);
                var res=ed.GetEntity(opt);if(res.Status!=PromptStatus.OK)return;
                using(var tr=doc.Database.TransactionManager.StartTransaction()){
                    Entity ent=(Entity)tr.GetObject(res.ObjectId,OpenMode.ForRead);
                    if(ent is BlockReference br)matchBlock=EffectiveName(tr,br);
                    else if(ent is Polyline pl && pl.Closed)matchLayer=pl.Layer;
                    else{ed.WriteMessage("\n图框必须是闭合矩形。\n");return;}
                    tr.Commit();
                }
                ed.WriteMessage("\n请框选需要打印的同类图框区域：");
            } else ed.WriteMessage(mode==2?"\n自动扫描全图有效图框：":"\n请框选要打印的图纸范围，回车确认：");
            using(var tr=doc.Database.TransactionManager.StartTransaction()){
                frames=mode==5?ManualWindows(ed):CollectFrames(ed,doc.Database,tr,mode==2,matchBlock,matchLayer,prefs,mode!=2&&mode!=4,mode!=4);
                tr.Commit();
            }
            if(frames.Count==0){ed.WriteMessage("\n未发现有效图框。可尝试图框型批打，或在打印设置启用对应图框类型。\n");return;}
            if(mode!=4){RunUnified(doc,frames,false,mode==3);return;}
            string outDir=DefaultOutDir(doc.Database,"PDF_OUT");
            foreach(var f in frames){
                f.FixedPaper=prefs.Paper=="按比例选纸"?null:prefs.Paper;
                f.ForceOrientation=prefs.Orientation;f.UseLineweights=prefs.Lineweights;
                if(f.Scale<=0)f.Scale=prefs.Scale;
            }
            PlotFrames2(doc,frames,prefs.Scale,outDir,prefs.Mono,0,prefs.Merge&&frames.Count>1,prefs.OpenResult,prefs.PdfStyle);
        }
        // ---------- 交互式入口（对话框） ----------
        [CommandMethod("EVANADV", CommandFlags.Modal)]
        public void BpInteractive()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            List<FrameInfo> frames;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                frames = CollectFrames(ed, db, tr, false);   // 手选任意实体
                tr.Commit();
            }
            if (frames.Count == 0) { ed.WriteMessage("\nBPLOT: 未选择图框\n"); return; }

            // 全局比例取 USERS1（与 EVANPLOTAUTO/EVAN1 一致；图框属性比例仍逐框优先）
            int globalScale = 100;
            try
            {
                object u1 = Application.GetSystemVariable("USERS1");
                int v;
                if (u1 != null && int.TryParse(u1.ToString(), out v) && v >= 1) globalScale = v;
            }
            catch { }

            string outDir = "";
            try
            {
                object u2 = Application.GetSystemVariable("USERS2");
                if (u2 != null) outDir = u2.ToString().Trim();
            }
            catch { }
            if (outDir.Length == 0) outDir = DefaultOutDir(db, "PDF_OUT");

            // 探测纸张表（detached 对象，不动当前布局）；设备缺失时明确报错而非异常弹窗
            List<Media> medias;
            try
            {
                PlotSettingsValidator val = PlotSettingsValidator.Current;
                using (PlotSettings probe = new PlotSettings(true))
                {
                    val.SetPlotConfigurationName(probe, DeviceName, null);
                    medias = ParseMediaList(val.GetCanonicalMediaNameList(probe));
                }
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\nBPLOT: 打印设备 " + DeviceName + " 不可用: " + ex.Message + "\n");
                return;
            }
            if (medias.Count == 0) { ed.WriteMessage("\nBPLOT: 打印设备无可用毫米纸张\n"); return; }

            BpForm form = new BpForm(frames, medias, globalScale, outDir, Path.GetFileName(db.Filename));
            Application.ShowModalDialog(form);
            if (form.DialogResult != System.Windows.Forms.DialogResult.OK || form.Selected == null
                || form.Selected.Count == 0) return;

            PlotFrames2(doc, form.Selected, globalScale, form.OutDir, form.Mono, form.Margin, form.Merge);
        }

        [CommandMethod("EVANFRAMECHECK")]
        public void BpFrameCheck()
        {
            Document doc=Application.DocumentManager.MdiActiveDocument;
            if(doc==null)return;
            using(Transaction tr=doc.Database.TransactionManager.StartTransaction()){
                var frames=CollectFrames(doc.Editor,doc.Database,tr,true);
                string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Evan","framecheck.log");
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var lines=new List<string>();lines.Add("COUNT="+frames.Count);
                foreach(var f in frames) lines.Add(string.Format(CultureInfo.InvariantCulture,"{0:F2},{1:F2},{2:F2},{3:F2}",f.MinX,f.MinY,f.MaxX-f.MinX,f.MaxY-f.MinY));
                File.WriteAllLines(path,lines,Encoding.UTF8);
                tr.Commit();
            }
        }
        // ---------- 自动化入口（accoreconsole / 脚本） ----------
        [CommandMethod("EVANPLOTAUTO", CommandFlags.Modal)]
        public void BpAuto()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;

            int scale = 100;
            string outDir = "";
            try
            {
                object u1 = Application.GetSystemVariable("USERS1");
                if (u1 != null)
                {
                    int v;
                    if (int.TryParse(u1.ToString(), out v) && v >= 1) scale = v;
                }
                object u2 = Application.GetSystemVariable("USERS2");
                if (u2 != null) outDir = u2.ToString();
            }
            catch { }

            Run(doc, true, scale, outDir);
        }

        // ---------- 图框学习：选一个真实图框块，自动记录块名+属性标签映射 ----------
        [CommandMethod("EVANTEACH",CommandFlags.Modal)]
        public void TeachRegion(){
            var doc=Application.DocumentManager.MdiActiveDocument;if(doc==null)return;var ed=doc.Editor;
            ed.WriteMessage("\n框选一张或多张完整图纸（散线/多段线/图块均可），回车后只勾选真正外框。学习不会修改DWG。");
            var prefs=new BpPreferences{RecognizeBlocks=true,RecognizeRectangles=true,RecognizeLines=true};
            List<FrameInfo> frames;
            using(var tr=doc.Database.TransactionManager.StartTransaction()){
                frames=CollectFrames(ed,doc.Database,tr,false,null,null,prefs,false,true);
                tr.Commit();
            }
            if(frames.Count==0)ed.WriteMessage("\n没有提取到闭合矩形边界；可以指定实际外框角点后再识别。");
            var selected=new List<FrameInfo>();
            while(true){
                using(var review=new CandidateReview(frames,selected,true)){
                    using(var marks=new FrameMarks()){
                        review.MarksChanged+=marks.Refresh;review.FocusChanged+=marks.Focus;
                        try{ed.SetImpliedSelection(new ObjectId[0]);}catch{}
                        Application.ShowModalDialog(review);
                    }
                    if(review.DialogResult==System.Windows.Forms.DialogResult.OK){SaveLearning(ed,review.Selected,review.Negative);return;}
                    if(review.DialogResult!=System.Windows.Forms.DialogResult.Retry||!review.AddWindow)return;
                    selected=review.Selected??new List<FrameInfo>();
                }
                ed.WriteMessage("\n请精确点取每张图纸外框的两个对角点，回车结束；无需将散线合并。");
                foreach(var window in ManualWindows(ed)){
                    var b=new FrameRules.Bounds(window.MinX,window.MinY,window.MaxX-window.MinX,window.MaxY-window.MinY);
                    double e=Math.Min(b.W,b.H)*.02;
                    var region=new FrameRules.Bounds(b.X-e,b.Y-e,b.W+2*e,b.H+2*e);
                    List<FrameInfo> candidates;
                    using(var tr=doc.Database.TransactionManager.StartTransaction()){
                        candidates=CollectFrames(ed,doc.Database,tr,true,null,null,prefs,false,true,region);tr.Commit();
                    }
                    double Distance(FrameInfo f){var q=f.Evidence.Box;return (Math.Abs(q.X-b.X)+Math.Abs(q.Y-b.Y)+Math.Abs(q.X+q.W-b.X-b.W)+Math.Abs(q.Y+q.H-b.Y-b.H))/Math.Min(b.W,b.H);}
                    var found=candidates.Where(f=>f.Evidence!=null&&f.Evidence.Border&&(FrameLibrary.Valid(f.Evidence.StructureFingerprint)||FrameLibrary.Valid(f.Evidence.Fingerprint))&&Distance(f)<=.08).OrderBy(Distance).FirstOrDefault();
                    if(found==null){ed.WriteMessage("\n指定位置没有可验证的稳定边框特征，未学习。可检查是否四边完整。");continue;}
                    var existing=frames.FirstOrDefault(f=>f.Evidence!=null&&SheetStructure.Same(f.Evidence.Box,found.Evidence.Box));
                    if(existing==null){frames.Add(found);existing=found;}
                    if(!selected.Contains(existing))selected.Add(existing);
                }
            }
        }
        void SaveLearning(Editor ed,IEnumerable<FrameInfo> frames,bool negative=false){
            var selected=frames.ToList();
            // Negative learning uses only exact geometry, never broad structural similarity.
            string Key(FrameInfo f)=>negative?f.Evidence?.Fingerprint:f.Evidence?.StructureFingerprint??f.Evidence?.Fingerprint;
            var chosen=selected.Where(f=>f.Evidence!=null&&f.Evidence.Border&&FrameLibrary.Valid(Key(f))).ToList();
            if(chosen.Count==0){System.Windows.Forms.MessageBox.Show("选中项没有可验证的稳定图框特征。请框选完整四边、内框及标题栏，或使用手动窗口打印。","Evan 图框学习");return;}
            if(System.Windows.Forms.MessageBox.Show((negative?"记录为非图框（仅排除完全匹配的几何样本）":"学习选中的真实图框")+" "+chosen.Count+" 张？"+(selected.Count>chosen.Count?"\n另有 "+(selected.Count-chosen.Count)+" 张缺乏稳定特征，未纳入。":""),"Evan 图框学习",System.Windows.Forms.MessageBoxButtons.YesNo,System.Windows.Forms.MessageBoxIcon.Question,System.Windows.Forms.MessageBoxDefaultButton.Button2)!=System.Windows.Forms.DialogResult.Yes)return;
            try{
                var lib=FrameLibrary.Load();int n=0;foreach(var f in chosen)if(negative?lib.Reject(Key(f),f.Evidence.Label):lib.Add(Key(f),f.Evidence.Label))n++;
                lib.Save(FrameLibrary.DefaultPath);
                System.Windows.Forms.MessageBox.Show("已保存 "+n+" 条新/更新记录。下一次框选识别生效；本次列表不会自动改变。","Evan 图框学习");
            }catch(System.Exception e){System.Windows.Forms.MessageBox.Show("图框库保存失败："+e.Message,"Evan");}
        }

        [CommandMethod("EVANTEACHBLOCK", CommandFlags.Modal)]
        public void BpTeach()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            PromptEntityOptions peo = new PromptEntityOptions("\n选择一个图框块: ");
            PromptEntityResult per = ed.GetEntity(peo);
            if (per.Status != PromptStatus.OK) return;

            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                BlockReference br = tr.GetObject(per.ObjectId, OpenMode.ForRead) as BlockReference;
                if (br == null)
                {
                    ed.WriteMessage("EVANTEACH: 选中的不是图块（闭合多段线图框无需学习，自动模式已支持）。\n");
                    return;
                }
                string name = EffectiveName(tr, br);
                List<string> nums = new List<string>(), ttl = new List<string>(), scl = new List<string>(),
                    rev = new List<string>(), dt = new List<string>();
                foreach (ObjectId id in br.AttributeCollection)
                {
                    AttributeReference ar = tr.GetObject(id, OpenMode.ForRead) as AttributeReference;
                    if (ar == null || ar.Tag == null) continue;
                    string tag = ar.Tag;
                    string u = tag.ToUpperInvariant();
                    // 分类判定与 CollectFrames 共用；图号判定排除 TITLE/NAME，避免 DRAWINGTITLE 被归为图号
                    if (IsNumberTag(tag, u)) nums.Add(tag);
                    else if (IsNameTag(tag, u)) ttl.Add(tag);
                    else if (tag.Contains("比例") || u.Contains("SCALE")) scl.Add(tag);
                    else if (tag.Contains("版次") || u.Contains("REV") || u.Contains("VERSION")) rev.Add(tag);
                    else if (tag.Contains("日期") || u.Contains("DATE")) dt.Add(tag);
                }
                string fingerprint=BlockFingerprint(tr,br,new Dictionary<ObjectId,string>());
                if(!HasRectangleBorder(br)||!FrameLibrary.Valid(fingerprint)){ed.WriteMessage("\n此图块没有可验证的矩形边界或稳定几何指纹；请使用候选确认或手动窗口，不按名称强制学习。");return;}
                try{var library=FrameLibrary.Load();if(library.Add(fingerprint,name))library.Save(FrameLibrary.DefaultPath);ed.WriteMessage("\n已确认归一化几何指纹："+name);}
                catch(System.Exception ex){ed.WriteMessage("\n学习失败："+ex.Message);return;}
                BPConfig c=BPConfig.Load();
                foreach (string t in nums) if (!ListContainsI(c.NumberTags, t)) c.NumberTags.Add(t);
                foreach (string t in ttl) if (!ListContainsI(c.NameTags, t)) c.NameTags.Add(t);
                foreach (string t in scl) if (!ListContainsI(c.ScaleTags, t)) c.ScaleTags.Add(t);
                foreach (string t in rev) if (!ListContainsI(c.RevTags, t)) c.RevTags.Add(t);
                foreach (string t in dt) if (!ListContainsI(c.DateTags, t)) c.DateTags.Add(t);
                c.Save();
                Cfg = BPConfig.Load();

                tr.Commit();
            }
            ed.WriteMessage("EVANTEACH: 几何学习库已保存；下次扫描匹配同结构图框。\n");
        }

        // ---------- 批量改图框信息（版次/日期） ----------
        [CommandMethod("EVANREV", CommandFlags.Modal)]
        public void BpRev()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            PromptSelectionResult psr = ed.GetSelection();
            if (psr.Status != PromptStatus.OK) return;

            PromptStringOptions ro = new PromptStringOptions("\n版次新值 (直接回车 = 自动 +1): ");
            PromptResult rr = ed.GetString(ro);
            if (rr.Status != PromptStatus.OK) return;
            string revNew = rr.StringResult == null ? "" : rr.StringResult.Trim();

            PromptStringOptions dopt = new PromptStringOptions("\n日期新值 (直接回车 = 今天): ");
            PromptResult dr = ed.GetString(dopt);
            if (dr.Status != PromptStatus.OK) return;
            string dateNew = dr.StringResult == null ? "" : dr.StringResult.Trim();
            if (dateNew.Length == 0) dateNew = DateTime.Now.ToString("yyyy.MM.dd");

            int changed = 0, frames = 0;
            using (DocumentLock dl = doc.LockDocument())
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                foreach (SelectedObject so in psr.Value)
                {
                    if (so == null) continue;
                    BlockReference br = tr.GetObject(so.ObjectId, OpenMode.ForWrite) as BlockReference;
                    if (br == null) continue;
                    frames++;
                    foreach (ObjectId id in br.AttributeCollection)
                    {
                        AttributeReference ar = tr.GetObject(id, OpenMode.ForWrite) as AttributeReference;
                        if (ar == null || ar.Tag == null) continue;
                        string tag = ar.Tag;
                        string u = tag.ToUpperInvariant();
                        bool isRev = TagMatch(Cfg.RevTags, tag) || tag.Contains("版次") || u.Contains("REV");
                        bool isDate = TagMatch(Cfg.DateTags, tag) || tag.Contains("日期") || u.Contains("DATE");
                        if (isRev)
                        {
                            string v = revNew;
                            if (v.Length == 0)
                            {
                                int cur, n;
                                if (int.TryParse((ar.TextString ?? "").Trim(), out cur)) n = cur + 1;
                                else n = 1;
                                v = n.ToString();
                            }
                            ed.WriteMessage("  " + tag + ": " + (ar.TextString ?? "") + " -> " + v + "\n");
                            ar.TextString = v;
                            changed++;
                        }
                        else if (isDate)
                        {
                            ed.WriteMessage("  " + tag + ": " + (ar.TextString ?? "") + " -> " + dateNew + "\n");
                            ar.TextString = dateNew;
                            changed++;
                        }
                    }
                }
                tr.Commit();
            }
            ed.WriteMessage("EVANREV: " + frames + " 个图框，更新 " + changed + " 处属性（U 命令可整体撤销）\n");
        }

        // ---------- 单张快打：默认参数，选完即出 ----------
        [CommandMethod("EVAN1", CommandFlags.Modal)]
        public void BpOne()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            ed.WriteMessage("\nBP1 单张快打：选择图框（任意实体，空格/回车确认）\n");

            int scale = 100;
            string outDir = "";
            try
            {
                object u1 = Application.GetSystemVariable("USERS1");
                int v;
                if (u1 != null && int.TryParse(u1.ToString(), out v) && v >= 1) scale = v;
            }
            catch { }
            try
            {
                object u2 = Application.GetSystemVariable("USERS2");
                if (u2 != null) outDir = u2.ToString();
            }
            catch { }

            Database db = doc.Database;
            List<FrameInfo> frames;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                frames = CollectFrames(ed, db, tr, false);
                tr.Commit();
            }
            if (frames.Count == 0)
            {
                ed.WriteMessage("EVAN1: 未选择图框\n");
                return;
            }
            PlotFrames(doc, frames, scale, outDir, ReadMono(), ReadMargin());
        }

        // Lisp 探针：验证 LispFunction 在控制台的注册情况
        [LispFunction("EVANVER")]
        public object BpVerLisp(ResultBuffer args)
        {
            return new ResultBuffer(new TypedValue((int)LispDataType.Text, "Evan v1.0"));
        }

        // ---------- 部署自检：验证当前环境里 PdfSharp 可加载、裁切管线可用 ----------
        // 非交互、秒级完成；用于 bundle/NETLOAD 等不同部署方式下的依赖排查
        [CommandMethod("EVANSELFTEST")]
        public void BpSelfTest()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            string logPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Evan", "selftest.log");
            Action<string> log = delegate(string s)
            {
                try { File.AppendAllText(logPath, DateTime.Now.ToString("HH:mm:ss ") + s + "\r\n", Encoding.UTF8); } catch { }
                if (doc != null) { try { doc.Editor.WriteMessage("\n" + s + "\n"); } catch { } }
            };
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(logPath));
                string tmp = Path.Combine(Path.GetTempPath(), "bp_selftest_src.pdf");
                PdfDocument d = new PdfDocument();
                PdfPage pg = d.AddPage();
                pg.Width = XUnit.FromMillimeter(100);
                pg.Height = XUnit.FromMillimeter(100);
                d.Save(tmp);
                d.Close();
                long before = new FileInfo(tmp).Length;
                bool cropped = CropPdf(tmp, 60, 60, 100, 100, 0);
                long after = cropped && File.Exists(tmp) ? new FileInfo(tmp).Length : -1;
                if (File.Exists(tmp)) File.Delete(tmp);
                log(cropped
                    ? "EVANSELFTEST 通过：PdfSharp 加载/保存/裁切均正常（" + before + "B -> " + after + "B, 60x60mm）"
                    : "EVANSELFTEST 失败：CropPdf 未生效（PdfSharp 缺失或写入失败）");
            }
            catch (System.Exception ex)
            {
                log("EVANSELFTEST 失败: " + ex.GetType().Name + ": " + ex.Message
                    + "（多为 PdfSharp.dll 未与 Evan.dll 同目录）");
            }
        }

        // ---------- 试验命令：单张打印预览（复用 BuildPage + 预览引擎，路线可行性验证） ----------
        // 选择图框后回车（或直接回车=自动识别取最大图框），弹出该图框的打印预览窗口。
        // 每一步骤写入 %APPDATA%\Evan\preview_test.log，供自动化验证与排障。
        [CommandMethod("EVANPREVIEW", CommandFlags.Modal)]
        public void BpPreviewTest()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            Database db = doc.Database;
            string logPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Evan", "preview_test.log");
            Action<string> log = delegate(string s)
            {
                string line = DateTime.Now.ToString("HH:mm:ss.fff ") + s;
                try { File.AppendAllText(logPath, line + "\r\n", Encoding.UTF8); } catch { }
                try { ed.WriteMessage("\n" + s); } catch { }
            };
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(logPath));
                File.WriteAllText(logPath, "");
            }
            catch { }
            log("EVANPREVIEW 开始");

            int scale = 100;
            try
            {
                object u1 = Application.GetSystemVariable("USERS1");
                int v;
                if (u1 != null && int.TryParse(u1.ToString(), out v) && v >= 1) scale = v;
            }
            catch { }

            // 图框来源：手选（回车结束）；未选则自动识别取最大者
            List<FrameInfo> frames;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                frames = CollectFrames(ed, db, tr, false);
                tr.Commit();
            }
            if (frames.Count == 0)
            {
                ed.WriteMessage("\n未手选图框，自动识别...");
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    frames = CollectFrames(ed, db, tr, true);
                    tr.Commit();
                }
                DropContained(frames);
            }
            if (frames.Count == 0) { log("未识别到图框，结束"); return; }
            FrameInfo f = frames[0];
            log(string.Format("图框就绪: {0}x{1} 图形单位（共识别 {2} 框）",
                (f.MaxX - f.MinX).ToString("0"), (f.MaxY - f.MinY).ToString("0"), frames.Count));

            PlotEngine pe = null;
            try
            {
                // 与 EVANPLOT 相同的参数构建（纸张表/CTB/BuildPage）
                PlotSettingsValidator val = PlotSettingsValidator.Current;
                List<Media> medias;
                using (PlotSettings probe = new PlotSettings(true))
                {
                    val.SetPlotConfigurationName(probe, DeviceName, null);
                    medias = ParseMediaList(val.GetCanonicalMediaNameList(probe));
                }
                if (medias.Count == 0) { log("打印设备无可用毫米纸张"); return; }
                string ctb = FindCtb(val);

                PlotInfo pi;
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    ObjectId layId = LayoutManager.Current.GetLayoutId("Model");
                    Layout lay = (Layout)tr.GetObject(layId, OpenMode.ForRead);
                    string mediaUsed; double paperW, paperH, trueW, trueH; int rotUsed;
                    pi = BuildPage(val, lay, f, scale, medias, doc, ctb, 0,
                        out mediaUsed, out paperW, out paperH, out trueW, out trueH, out rotUsed);
                    tr.Commit();
                    log(string.Format("BuildPage OK: 纸张={0} 旋转={1}° 比例=1:{2} 图幅={3}x{4}mm 落纸={5}x{6}mm",
                        mediaUsed, rotUsed, scale, trueW.ToString("0.#"), trueH.ToString("0.#"),
                        paperW.ToString("0.#"), paperH.ToString("0.#")));
                }

                log("CreatePreviewEngine((int)PreviewEngineFlags.Plot)...");
                pe = PlotFactory.CreatePreviewEngine((int)PreviewEngineFlags.Plot);
                log("预览引擎创建成功");

                pe.BeginPlot(null, null);
                pe.BeginDocument(pi, Path.GetFileName(doc.Name), null, 1, false, null);
                pe.BeginPage(new PlotPageInfo(), pi, true, null);
                pe.BeginGenerateGraphics(null);
                pe.EndGenerateGraphics(null);
                pe.EndPage(null);
                log("页面渲染完成（预览窗口应已弹出，关闭后继续）");
                pe.EndDocument(null);
                pe.EndPlot(null);
                log("== 预览流程全部成功 ==");
            }
            catch (System.Exception ex)
            {
                log("预览失败 @ " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        // ---------- 交互式批量出图并合成单 PDF ----------
        [CommandMethod("EVANPLOTMERGE", CommandFlags.Modal)]
        public void BpMerge()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;

            int scale;
            string outDir;
            if (!PromptScaleDir(ed, out scale, out outDir)) return;

            Database db = doc.Database;
            List<FrameInfo> frames;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                frames = CollectFrames(ed, db, tr, false);
                tr.Commit();
            }
            if (frames.Count == 0) { ed.WriteMessage("EVANPLOTMERGE: 未选择图框\n"); return; }
            PlotFrames2(doc, frames, scale, outDir, ReadMono(), ReadMargin(), true);
        }

        bool PromptScaleDir(Editor ed, out int scale, out string outDir)
        {
            scale = 100; outDir = "";
            PromptIntegerOptions po = new PromptIntegerOptions("\n输入打印比例分母 (1:n 的 n): ");
            po.DefaultValue = 100;
            po.UseDefaultValue = true;
            po.LowerLimit = 1;
            po.UpperLimit = 100000;
            PromptIntegerResult pir = ed.GetInteger(po);
            if (pir.Status != PromptStatus.OK) return false;
            scale = pir.Value;

            PromptStringOptions so = new PromptStringOptions("\n输出目录 (直接回车 = DWG所在目录\\PDF_OUT): ");
            PromptResult sr = ed.GetString(so);
            if (sr.Status != PromptStatus.OK) return false;
            outDir = sr.StringResult == null ? "" : sr.StringResult.Trim();
            return true;
        }

        bool ReadMono()
        {
            try
            {
                object u3 = Application.GetSystemVariable("USERS3");
                if (u3 != null && u3.ToString().Trim() == "0") return false;
            }
            catch { }
            return true;
        }

        // ---------- 布局批量出图：逐布局用其自身页面设置出 PDF ----------
        [CommandMethod("EVANL", CommandFlags.Modal)]
        public void BpLayouts()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            Database db = doc.Database;
            string outDir = "";
            try { object u2 = Application.GetSystemVariable("USERS2"); if (u2 != null) outDir = u2.ToString().Trim(); } catch { }
            if (outDir.Length == 0) outDir = DefaultOutDir(db, "PDF_OUT");
            Directory.CreateDirectory(outDir);

            object oldBg = null;
            try { oldBg = Application.GetSystemVariable("BACKGROUNDPLOT"); Application.SetSystemVariable("BACKGROUNDPLOT", 0); } catch { }

            int ok = 0, fail = 0;
            PlotEngine pe = null;
            try
            {
                pe = PlotFactory.CreatePublishEngine();
                pe.BeginPlot(null, null);
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    DBDictionary layDict = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
                    foreach (DBDictionaryEntry de in layDict)
                    {
                        Layout lay = (Layout)tr.GetObject(de.Value, OpenMode.ForRead);
                        if (lay.ModelType) continue;   // 模型空间走 EVANPLOT
                        try
                        {
                            PlotInfo pi = new PlotInfo();
                            pi.Layout = lay.ObjectId;
                            PlotInfoValidator piv = new PlotInfoValidator();
                            piv.MediaMatchingPolicy = MatchingPolicy.MatchEnabled;
                            piv.Validate(pi);
                            string file = Path.Combine(outDir, Sanitize(lay.LayoutName) + ".pdf");
                            pe.BeginDocument(pi, Path.GetFileName(doc.Name), null, 1, true, file);
                            EmitPage(pe, pi, true);
                            pe.EndDocument(null);
                            ok++;
                            ed.WriteMessage("  [OK] " + lay.LayoutName + " -> " + Path.GetFileName(file) + "\n");
                        }
                        catch (System.Exception ex)
                        {
                            fail++;
                            ed.WriteMessage("  [FAIL] " + lay.LayoutName + ": " + ex.Message + "\n");
                        }
                    }
                    tr.Commit();
                }
            }
            catch (System.Exception ex) { ed.WriteMessage("EVANL 致命错误: " + ex.Message + "\n"); }
            finally { if (pe != null) { try { pe.EndPlot(null); } catch { } } }
            ed.WriteMessage(string.Format("BPL_SUMMARY OK={0} FAIL={1}\n", ok, fail));
            if (oldBg != null) { try { Application.SetSystemVariable("BACKGROUNDPLOT", oldBg); } catch { } }
        }

        // ---------- 按图框拆分 DWG（WBLOCK，每框一个文件） ----------
        [CommandMethod("EVANSPLIT", CommandFlags.Modal)]
        public void BpSplit()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Editor ed = doc.Editor;
            Database db = doc.Database;
            string outDir = "";
            try { object u2 = Application.GetSystemVariable("USERS2"); if (u2 != null) outDir = u2.ToString().Trim(); } catch { }
            if (outDir.Length == 0) outDir = DefaultOutDir(db, "DWG_SPLIT");
            Directory.CreateDirectory(outDir);

            List<FrameInfo> frames;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                frames = CollectFrames(ed, db, tr, false);   // 手选（任意实体）
                tr.Commit();
            }
            if (frames.Count == 0) { ed.WriteMessage("EVANSPLIT: 未选择图框\n"); return; }
            int before = frames.Count;
            DropContained(frames);
            if (frames.Count < before)
                ed.WriteMessage("EVANSPLIT: 剔除包含/重复图框 " + (before - frames.Count) + " 个，实际 " + frames.Count + " 个\n");

            HashSet<string> usedNames = new HashSet<string>();
            int seq = 0, ok = 0, fail = 0;
            using (DocumentLock dl = doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                // 外接框一次性缓存，避免逐框全量扫描实体并重算 GeometricExtents（O(F×N) → O(N + F×命中)）
                List<EntBox> boxes = BuildEntityBoxes(tr, ms);
                foreach (FrameInfo f in frames)
                {
                    seq++;
                    string fname = ApplyTemplate(f, f.Scale > 0 ? f.Scale : 100, seq);
                    string baseName = Sanitize(fname);
                    string uniq = baseName;
                    int k = 2;
                    while (!usedNames.Add(uniq.ToUpperInvariant()) || File.Exists(Path.Combine(outDir, uniq + ".pdf")))
                        uniq = baseName + "_" + (k++);
                    try
                    {
                        ObjectIdCollection ids = new ObjectIdCollection();
                        foreach (EntBox b in boxes)
                        {
                            if (b.MinX <= f.MaxX && b.MaxX >= f.MinX &&
                                b.MinY <= f.MaxY && b.MaxY >= f.MinY)
                                ids.Add(b.Id);
                        }
                        if (ids.Count == 0) { fail++; ed.WriteMessage("  [FAIL] " + uniq + ": 无实体\n"); continue; }
                        Database newDb = db.Wblock(ids, new Point3d(f.MinX, f.MinY, 0));
                        string file = Path.Combine(outDir, uniq + ".dwg");
                        newDb.SaveAs(file, DwgVersion.Current);
                        newDb.Dispose();
                        ok++;
                        ed.WriteMessage("  [OK] " + uniq + ".dwg (" + ids.Count + " 实体)\n");
                    }
                    catch (System.Exception ex)
                    {
                        fail++;
                        ed.WriteMessage("  [FAIL] " + uniq + ": " + ex.Message + "\n");
                    }
                }
                tr.Commit();
            }
            ed.WriteMessage(string.Format("BPSPLIT_SUMMARY OK={0} FAIL={1}\n", ok, fail));
        }

        // ---------- 主流程 ----------
        public void Run(Document doc, bool autoMode, int scale, string outDir)
        {
            Editor ed = doc.Editor;
            Database db = doc.Database;

            if (outDir == null || outDir.Length == 0)
                outDir = Path.Combine(Path.GetDirectoryName(db.Filename), "PDF_OUT");

            List<FrameInfo> frames;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                frames = CollectFrames(ed, db, tr, autoMode);
                tr.Commit();
            }

            if (frames.Count == 0)
            {
                ed.WriteMessage("\nBPLOT: 未找到图框（图块名需含 图框/TK/FRAME 或为已学习块名，或多段线为闭合矩形）。\n");
                ed.WriteMessage("BPLOT_SUMMARY OK=0 FAIL=0\n");
                return;
            }

            // 黑白打印默认开（USERS3=0 可关）；留白 USERS4（正=放大纸张保比例，负=固定纸张调比例）
            bool mono = true;
            try
            {
                object u3 = Application.GetSystemVariable("USERS3");
                if (u3 != null && u3.ToString().Trim() == "0") mono = false;
            }
            catch { }

            PlotFrames(doc, frames, scale, outDir, mono, ReadMargin());
        }

        double ReadMargin()
        {
            try
            {
                object u4 = Application.GetSystemVariable("USERS4");
                if (u4 != null)
                {
                    double m;
                    if (double.TryParse(u4.ToString().Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out m))
                        return m;
                }
            }
            catch { }
            return 0;
        }

        bool ReadMerge()
        {
            // USERS6 不存在（AutoCAD 只有 USERS1-5），合并开关走环境变量
            return Environment.GetEnvironmentVariable("EVAN_MERGE") == "1";
        }

        // ---------- 批量出图核心（EVANPLOT/EVANPLOTAUTO/EVAN1 共用） ----------
        void PlotFrames(Document doc, List<FrameInfo> frames, int scale, string outDir, bool mono, double margin)
        {
            PlotFrames2(doc, frames, scale, outDir, mono, margin, ReadMerge());
        }

        void PlotFrames2(Document doc, List<FrameInfo> frames, int scale, string outDir, bool mono, double margin, bool merge, bool openResult=false,string requestedStyle=null)
        {
            Editor ed = doc.Editor;

            string resolvedStyle;
            try{resolvedStyle=ResolveStyle(PlotSettingsValidator.Current,doc,requestedStyle,mono);}
            catch(System.Exception ex){ed.WriteMessage("\n打印已停止："+ex.Message+"\n");return;}
            ed.WriteMessage("\n打印样式："+(resolvedStyle??PrintStyleRules.None)+"\n");
            // Enterprise-safe: direct native CAD publishing, without opening existing protected PDFs.
            if (merge) {
                PublishNativePdf(doc, frames, scale, outDir, mono, margin, openResult,requestedStyle);
                return;
            }
            object oldBg = null;
            try
            {
                oldBg = Application.GetSystemVariable("BACKGROUNDPLOT");
                Application.SetSystemVariable("BACKGROUNDPLOT", 0);
            }
            catch { }

            int beforeDedupe = frames.Count;
            DropContained(frames);
            if (frames.Count < beforeDedupe)
                ed.WriteMessage("\nBPLOT: 剔除包含/重复图框 " + (beforeDedupe - frames.Count)
                    + " 个，实际出图 " + frames.Count + " 个\n");
            if (outDir == null || outDir.Trim().Length == 0)
                outDir = DefaultOutDir(doc.Database, "PDF_OUT");
            ed.WriteMessage(string.Format("\nBPLOT v1.0: {0} 个图框，比例 1:{1}{2}{3}{4}，输出 {5}\n",
                frames.Count, scale, "，样式 "+(resolvedStyle??PrintStyleRules.None),
                margin != 0 ? "，留白" + margin.ToString("0.##") + "mm" : "",
                merge ? "，合成单PDF" : "", outDir));

            int ok = 0, fail = 0;
            List<string[]> csvRows = new List<string[]>();

            PlotEngine pe = null;
            try
            {
                Directory.CreateDirectory(outDir);
                pe = PlotFactory.CreatePublishEngine();
                pe.BeginPlot(null, null);

                using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
                {
                    ObjectId layId = LayoutManager.Current.GetLayoutId("Model");
                    Layout lay = tr.GetObject(layId, OpenMode.ForWrite) as Layout;
                    if (lay == null)
                        throw new System.Exception("无法打开 Model 布局");

                    PlotSettingsValidator val = PlotSettingsValidator.Current;

                    // 设备 + 可用纸张表（只取一次，用 detached 对象探测）
                    List<Media> medias;
                    using (PlotSettings probe = new PlotSettings(true))
                    {
                        val.SetPlotConfigurationName(probe, DeviceName, null);
                        medias = ParseMediaList(val.GetCanonicalMediaNameList(probe));
                    }
                    if (medias.Count == 0)
                        throw new System.Exception("打印设备 " + DeviceName + " 无可用毫米纸张");

                    string ctb=resolvedStyle;
                    HashSet<string> usedNames = new HashSet<string>();
                    string mergedPath = merge
                        ? Path.Combine(outDir, Sanitize(Path.GetFileNameWithoutExtension(doc.Name)) + "_合并.pdf")
                        : null;
                    _visCache.Clear();

                    // 模型空间实体外接框清单（一次遍历缓存，窗口可见性扫描用）
                    List<EntBox> msBoxes;
                    {
                        BlockTable bt2 = (BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                        BlockTableRecord ms2 = (BlockTableRecord)tr.GetObject(bt2[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                        msBoxes = BuildEntityBoxes(tr, ms2);
                    }

                    // 阶段一：逐框构建页面设置（跳过窗口内无可见内容的空图框）
                    var pages = new List<object[]>();
                    int seq = 0;
                    foreach (FrameInfo f in frames)
                    {
                        seq++;
                        int fscale = f.Scale > 0 ? f.Scale : scale;
                        string fname = ApplyTemplate(f, fscale, seq);
                        string baseName = Sanitize(fname);
                        string uniq = baseName;
                        int k = 2;
                        while (!usedNames.Add(uniq.ToUpperInvariant()) || File.Exists(Path.Combine(outDir, uniq + ".pdf")))
                            uniq = baseName + "_" + (k++);

                        if (CountVisibleInWindow(tr, msBoxes, f) == 0)
                        {
                            ed.WriteMessage("  [SKIP] " + fname + "（窗口内无可见内容：图层冻结/关闭或内容为空）\n");
                            csvRows.Add(new string[] { seq.ToString(), "",
                                f.Number ?? "", f.Title ?? "", "1:" + fscale, "", "SKIP(无可见内容)" });
                            continue;
                        }

                        try
                        {
                            if (string.IsNullOrEmpty(f.FixedPaper) && fscale != scale)
                                ed.WriteMessage("  [note] " + fname + " 使用图框内比例 1:" + fscale + "\n");
                            string mediaUsed;
                            double paperW, paperH, trueW, trueH;
                            int rotUsed;
                            PlotInfo pi = BuildPage(val, lay, f, fscale, medias, doc, ctb, margin,
                                out mediaUsed, out paperW, out paperH, out trueW, out trueH, out rotUsed);
                            string csvName = merge ? ("#第" + (pages.Count + 1) + "页") : (uniq + ".pdf");
                            // 仅当"纸张大于内容超过 0.5mm"才需要裁切：
                            // 负留白语义=固定纸张，纸张小于内容(clipRisk 布满)时也不得裁
                            bool crop = margin >= 0 && trueW > 0 &&
                                (paperW - trueW > 0.5 || paperH - trueH > 0.5);
                            pages.Add(new object[] { pi, uniq, csvName,
                                new string[] { seq.ToString(), csvName, f.Number ?? "", f.Title ?? "",
                                    (string.IsNullOrEmpty(f.FixedPaper)?"1:" + fscale:"适合"+f.FixedPaper), mediaUsed, "OK" },
                                paperW, paperH, trueW, trueH, crop, rotUsed });
                        }
                        catch (System.Exception ex)
                        {
                            fail++;
                            ed.WriteMessage("  [FAIL] " + fname + ": " + ex.Message + "\n");
                            csvRows.Add(new string[] { seq.ToString(), "", f.Number ?? "", f.Title ?? "",
                                "1:" + fscale, "", "FAIL" });
                        }
                    }

                    // 阶段二：逐框出 PDF（该路径久经验证）
                    foreach (object[] p in pages)
                    {
                        PlotInfo pi = (PlotInfo)p[0];
                        string file = Path.Combine(outDir, (string)p[1] + ".pdf");
                        try
                        {
                            pe.BeginDocument(pi, Path.GetFileName(doc.Name), null, 1, true, file);
                            EmitPage(pe, pi, true);
                            pe.EndDocument(null);
                            ok++;
                            ed.WriteMessage("  [OK] " + (string)p[2] + "\n");
                        }
                        catch (System.Exception ex)
                        {
                            fail++;
                            try { pe.EndDocument(null); } catch { }   // BeginDocument 成功后半途失败时复位引擎
                            ((string[])p[3])[6] = "FAIL";             // CSV 与统计同步，不再虚计 OK
                            ed.WriteMessage("  [FAIL] " + (string)p[2] + ": " + ex.Message + "\n");
                        }
                    }

                    // Direct PDF output only: no read/overwrite of enterprise-protected PDF files.
                    // The native standard sheet is preserved, including whitespace if applicable.
                    foreach (object[] p in pages) csvRows.Add((string[])p[3]);
                    tr.Commit();
                }
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("EVANPLOT 致命错误: " + ex.Message + "\n");
            }
            finally
            {
                if (pe != null)
                {
                    try { pe.EndPlot(null); } catch { }
                }
            }

            // No CSV files in the output folder.
            if(openResult && ok>0) TryOpen(outDir);
            ed.WriteMessage(string.Format("\nBPLOT_SUMMARY OK={0} FAIL={1}\n", ok, fail));

            if (oldBg != null)
            {
                try { Application.SetSystemVariable("BACKGROUNDPLOT", oldBg); } catch { }
            }
        }

        [CommandMethod("EVANNATIVEVERIFY")]
        public void BpNativeVerify()
        {
            Document doc=Application.DocumentManager.MdiActiveDocument;
            if(doc==null||!string.Equals(Path.GetFileName(doc.Name),"bp-native-test.dwg",StringComparison.OrdinalIgnoreCase))return;
            List<FrameInfo> fs;
            using(var tr=doc.Database.TransactionManager.StartTransaction()){
                fs=CollectFrames(doc.Editor,doc.Database,tr,true);tr.Commit();
            }
            foreach(var f in fs)f.FixedPaper="A4";
            PublishNativePdf(doc,fs,1,Path.Combine(Path.GetDirectoryName(doc.Database.Filename),"native-output"),true,0);
        }
        bool TryNativeCompatible(Document doc,List<FrameInfo> frames,int scale,string outDir,bool mono,double margin,bool openResult,string requestedStyle=null){
            var ed=doc.Editor;
            string final=null,temp=null;
            object oldBg=null;
            try{
                if(frames.Count<1)return false;
                if(PlotFactory.ProcessPlotState!=ProcessPlotState.NotPlotting)return false;
                oldBg=Application.GetSystemVariable("BACKGROUNDPLOT");
                Application.SetSystemVariable("BACKGROUNDPLOT",0);
                var infos=new List<PlotInfo>();
                using(var tr=doc.Database.TransactionManager.StartTransaction()){
                    var lay=(Layout)tr.GetObject(LayoutManager.Current.GetLayoutId("Model"),OpenMode.ForRead);
                    var val=PlotSettingsValidator.Current;List<Media> medias;
                    using(var probe=new PlotSettings(true)){
                        val.SetPlotConfigurationName(probe,DeviceName,null);
                        medias=ParseMediaList(val.GetCanonicalMediaNameList(probe));
                    }
                    string ctb=ResolveStyle(val,doc,requestedStyle,mono);
                    foreach(var f in frames){
                        int sc=f.Scale>0?f.Scale:scale;string m;double pw,ph,tw,th;int rot;
                        infos.Add(BuildPage(val,lay,f,sc,medias,doc,ctb,margin,out m,out pw,out ph,out tw,out th,out rot));
                    }
                    for(int i=1;i<infos.Count;i++)if(!infos[0].IsCompatibleDocument(infos[i])){
                        ed.WriteMessage("\n纸张或方向不同，切换原生多图幅发布。\n");return false;
                    }
                    Directory.CreateDirectory(outDir);
                    string bn=Sanitize(Path.GetFileNameWithoutExtension(doc.Name))+"_合并";
                    final=Path.Combine(outDir,bn+".pdf");
                    for(int i=2;File.Exists(final);i++)final=Path.Combine(outDir,bn+"_"+i+".pdf");
                    temp=Path.Combine(outDir,"Evan_"+Guid.NewGuid().ToString("N")+".pdf");
                    using(var pe=PlotFactory.CreatePublishEngine()){
                        bool plot=false,document=false;
                        try{
                            pe.BeginPlot(null,null);plot=true;
                            pe.BeginDocument(infos[0],doc.Name,null,1,true,temp);document=true;
                            for(int i=0;i<infos.Count;i++){
                                EmitPage(pe,infos[i],i==infos.Count-1);
                                ed.WriteMessage("\nBPLOT 原生多页： "+(i+1)+"/"+infos.Count);
                            }
                            pe.EndDocument(null);document=false;
                            pe.EndPlot(null);plot=false;
                        }finally{
                            if(document)try{pe.EndDocument(null);}catch{}
                            if(plot)try{pe.EndPlot(null);}catch{}
                        }
                    }
                    tr.Commit();
                }
                if(!File.Exists(temp)||new FileInfo(temp).Length<=8192)throw new System.Exception("CAD未生成有效大小的PDF");
                File.Move(temp,final);
                ed.WriteMessage("\n原生合成完成，请核对实际页数 "+frames.Count+"：\n"+final+"\n");
                if(openResult)TryOpen(final);
                return true;
            }catch(System.Exception e){
                ed.WriteMessage("\n原生兼容页面打印失败，尝试原生发布："+e.Message+"\n");return false;
            }finally{
                if(temp!=null)try{if(File.Exists(temp))File.Delete(temp);}catch{}
                if(oldBg!=null)try{Application.SetSystemVariable("BACKGROUNDPLOT",oldBg);}catch{}
            }
        }
        // CAD native multi-sheet publishing: use one named model view + named page setup per
        // selected frame in a scratch DWG in the SAME project directory, never touch original.
        // The authorized CAD publisher writes PDF directly under the existing protection policy.
        void PublishNativePdf(Document doc,List<FrameInfo> frames,int scale,string outDir,bool mono,double margin,bool openResult=false,string requestedStyle=null)
        {
            Editor ed=doc.Editor;
            try{ResolveStyle(PlotSettingsValidator.Current,doc,requestedStyle,mono);}catch(System.Exception ex){ed.WriteMessage("\n合并已停止："+ex.Message);return;}
            DropContained(frames);
            if(frames.Count==0){ed.WriteMessage("\nBPLOT: 未找到有效图框。\n");return;}
            string project=Path.GetDirectoryName(doc.Database.Filename);
            if(string.IsNullOrEmpty(project)||!Directory.Exists(project)){
                ed.WriteMessage("\n合成PDF前请先保存图纸。\n");return;
            }
            if(string.IsNullOrWhiteSpace(outDir))outDir=DefaultOutDir(doc.Database,"PDF_OUT");
            Directory.CreateDirectory(outDir);
            if(TryNativeCompatible(doc,frames,scale,outDir,mono,margin,openResult,requestedStyle))return;
            string token=Guid.NewGuid().ToString("N").Substring(0,12);
            string baseName=Sanitize(Path.GetFileNameWithoutExtension(doc.Name))+"_合并";
            string final=Path.Combine(outDir,baseName+".pdf");
            for(int i=2;File.Exists(final);i++)final=Path.Combine(outDir,baseName+"_"+i+".pdf");
            string scratch=Path.Combine(project,"Evan_"+token+".dwg");
            string tempPdf=Path.Combine(outDir,"Evan_"+token+".pdf");
            string logDir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Evan");
            Directory.CreateDirectory(logDir);
            string log=Path.Combine(logDir,"publish-"+token+".log");
            string dsdFile=Path.Combine(project,"Evan_"+token+".dsd");
            object oldBg=null,oldFd=null;
            Database oldDb=HostApplicationServices.WorkingDatabase;
            try {
                oldBg=Application.GetSystemVariable("BACKGROUNDPLOT");
                oldFd=Application.GetSystemVariable("FILEDIA");
                Application.SetSystemVariable("BACKGROUNDPLOT",0);
                Application.SetSystemVariable("FILEDIA",0);
                // Build plot settings on the source (read-only layout, detached PlotSettings).
                var infos=new List<PlotInfo>();
                using(Transaction tr=doc.Database.TransactionManager.StartTransaction()){
                    Layout lay=(Layout)tr.GetObject(LayoutManager.Current.GetLayoutId("Model"),OpenMode.ForRead);
                    var val=PlotSettingsValidator.Current;
                    List<Media> medias;
                    using(var probe=new PlotSettings(true)){
                        val.SetPlotConfigurationName(probe,DeviceName,null);
                        medias=ParseMediaList(val.GetCanonicalMediaNameList(probe));
                    }
                    if(medias.Count==0)throw new System.Exception("找不到PDF打印纸张");
                    string ctb=ResolveStyle(val,doc,requestedStyle,mono);
                    foreach(var f in frames){
                        int sc=f.Scale>0?f.Scale:scale;
                        string med;double pw,ph,tw,th;int rot;
                        infos.Add(BuildPage(val,lay,f,sc,medias,doc,ctb,margin,out med,out pw,out ph,out tw,out th,out rot));
                    }
                    tr.Commit();
                }
                using(var clone=doc.Database.Wblock()){
                    HostApplicationServices.WorkingDatabase=clone;
                    using(var tr=clone.TransactionManager.StartTransaction()){
                        var views=(ViewTable)tr.GetObject(clone.ViewTableId,OpenMode.ForWrite);
                        var val=PlotSettingsValidator.Current;
                        for(int i=0;i<frames.Count;i++){
                            var f=frames[i];
                            string name="BP"+token+"_"+(i+1).ToString("000");
                            var vr=new ViewTableRecord();
                            vr.Name=name;
                            vr.ViewDirection=Vector3d.ZAxis;
                            vr.Target=Point3d.Origin;
                            double ring=margin<0?(-margin)*(f.Scale>0?f.Scale:scale):0;
                            vr.CenterPoint=new Point2d((f.MinX+f.MaxX)/2,(f.MinY+f.MaxY)/2);
                            vr.Width=f.MaxX-f.MinX+2*ring;
                            vr.Height=f.MaxY-f.MinY+2*ring;
                            views.Add(vr);tr.AddNewlyCreatedDBObject(vr,true);
                            var ps=new PlotSettings(true);
                            ps.CopyFrom(infos[i].OverrideSettings);
                            ps.PlotSettingsName=name;
                            val.SetPlotViewName(ps,name);
                            val.SetPlotType(ps,Autodesk.AutoCAD.DatabaseServices.PlotType.View);
                            val.SetPlotCentered(ps,true);
                            ps.AddToPlotSettingsDictionary(clone);
                            tr.AddNewlyCreatedDBObject(ps,true);
                        }
                        tr.Commit();
                    }
                    clone.SaveAs(scratch,DwgVersion.Current);
                }
                HostApplicationServices.WorkingDatabase=oldDb;
                using(var entries=new DsdEntryCollection()){
                    for(int i=0;i<frames.Count;i++){
                        string name="BP"+token+"_"+(i+1).ToString("000");
                        var entry=new DsdEntry();
                        entry.DwgName=scratch;
                        entry.Layout="Model";
                        entry.Nps=name;
                        entry.NpsSourceDwg=scratch;
                        entry.Title=(i+1).ToString("000")+"_"+Sanitize(ApplyTemplate(frames[i],frames[i].Scale>0?frames[i].Scale:scale,i+1));
                        entries.Add(entry);
                    }
                    using(var dsd=new DsdData()){
                        dsd.SetDsdEntryCollection(entries);
                        dsd.SheetType=SheetType.MultiPdf;
                        dsd.DestinationName=tempPdf;
                        dsd.ProjectPath=outDir;
                        dsd.LogFilePath=log;
                        dsd.PromptForDwfName=false;
                        dsd.IsSheetSet=false;
                        dsd.WriteDsd(dsdFile);
                        // Some AutoCAD builds omit Nps from serialized DSD; fill only our generated setup rows.
                        Compat.RegisterEncodings();
                        Encoding enc;
                        string dsdText;
                        try {
                            enc=new UTF8Encoding(false,true);
                            dsdText=File.ReadAllText(dsdFile,enc);
                        } catch(DecoderFallbackException) {
                            enc=Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage);
                            dsdText=File.ReadAllText(dsdFile,enc);
                        }
                        int setupIndex=0;
                        dsdText=Regex.Replace(dsdText,@"(?m)^Setup=[^\r\n]*",m=>{
                            if(setupIndex>=frames.Count)throw new System.Exception("DSD页面设置数量异常");
                            return "Setup=BP"+token+"_"+(++setupIndex).ToString("000");
                        });
                        if(setupIndex!=frames.Count)throw new System.Exception("DSD页面设置数量不一致");
                        dsdText=Regex.Replace(dsdText,@"(?im)^PromptForDwfName=TRUE","PromptForDwfName=FALSE");
                        File.WriteAllText(dsdFile,dsdText,enc);
                        dsd.ReadDsd(dsdFile);
                        // Native publisher uses the named page setups; do not read protected PDF bytes.
                        var cfg=PlotConfigManager.SetCurrentConfig(DeviceName);
                        Application.Publisher.PublishExecute(dsd,cfg);
                    }
                }
                if(!File.Exists(tempPdf)||new FileInfo(tempPdf).Length<=8192)
                    throw new System.Exception("CAD未生成有效大小的合成文件，请查看发布日志 "+log);
                File.Move(tempPdf,final); if(openResult)TryOpen(final);
                ed.WriteMessage("\nBPLOT 原生发布完成：请求 "+frames.Count+" 页；请核对PDF实际页数。\n"+final+"\n");
            }
            catch(System.Exception ex){
                ed.WriteMessage("\nBPLOT 原生合成失败："+ex.Message+"\n发布日志："+log+"\n");
                try{File.AppendAllText(log,Environment.NewLine+ex.ToString(),Encoding.UTF8);}catch{}
            }
            finally{
                HostApplicationServices.WorkingDatabase=oldDb;
                if(oldBg!=null)try{Application.SetSystemVariable("BACKGROUNDPLOT",oldBg);}catch{}
                if(oldFd!=null)try{Application.SetSystemVariable("FILEDIA",oldFd);}catch{}
                // Delete only generated scratch artifacts. Existing user PDFs remain untouched.
                foreach(string p in new[]{scratch,Path.ChangeExtension(scratch,".bak"),Path.ChangeExtension(scratch,".dwl"),Path.ChangeExtension(scratch,".dwl2"),dsdFile,tempPdf})
                    try{if(File.Exists(p))File.Delete(p);}catch{}
            }
        }
        static void TryOpen(string path){try{Process.Start(new ProcessStartInfo(path){UseShellExecute=true});}catch{}}
        // 文件名规则模板：{图号}{图名}{比例}{日期}{序号}；对话框可逐框指定 NameOverride
        public static string ApplyTemplate(FrameInfo f, int scale, int seq)
        {
            if (f.NameOverride != null && f.NameOverride.Trim().Length > 0)
                return f.NameOverride.Trim();

            bool hasInfo = (f.Number != null && f.Number.Length > 0) || (f.Title != null && f.Title.Length > 0);
            if (!hasInfo) return "Sheet" + seq.ToString("000");

            string t = Cfg.HasTemplate ? Cfg.FileTemplate : "{图号}_{图名}";
            string r = t.Replace("{图号}", f.Number == null ? "" : f.Number)
                        .Replace("{图名}", f.Title == null ? "" : f.Title)
                        .Replace("{比例}", "1:" + scale)
                        .Replace("{日期}", DateTime.Now.ToString("yyyyMMdd"))
                        .Replace("{序号}", seq.ToString("000"));
            while (r.Contains("__")) r = r.Replace("__", "_");
            r = r.Trim('_', '-', '.', ' ');
            if (r.Length == 0)
            {
                if (f.Number != null && f.Number.Length > 0) r = f.Number;
                else r = f.Title;
            }
            return r;
        }

        // 图纸目录 CSV + 纸张统计（A 系折算 A4 当量；按序号排序输出）
        void WriteCsvAndStats(string outDir, List<string[]> rows, Editor ed)
        {
            try
            {
                // 行按序号排序（SKIP 行与 OK 行原本分组乱序，阅读困难）
                List<string[]> ordered = new List<string[]>(rows);
                ordered.Sort(delegate(string[] a, string[] b)
                {
                    int ia, ib;
                    int.TryParse(a[0], out ia);
                    int.TryParse(b[0], out ib);
                    return ia.CompareTo(ib);
                });
                StringBuilder sb = new StringBuilder();
                sb.Append("序号,文件名,图号,图名,比例,纸张,结果\r\n");
                Dictionary<string, int> cnt = new Dictionary<string, int>();
                foreach (string[] r in ordered)
                {
                    sb.Append(r[0]).Append(',').Append(Csv(r[1])).Append(',')
                      .Append(Csv(r[2])).Append(',').Append(Csv(r[3])).Append(',')
                      .Append(r[4]).Append(',').Append(Csv(r[5])).Append(',').Append(r[6]).Append("\r\n");
                    if (r[6] == "OK")
                    {
                        // 裁切过的页优先按真实图幅（"->WxHmm"后缀）折算，避免按整幅原纸高估
                        string std = null;
                        int arrow = r[5].IndexOf("->");
                        if (arrow >= 0)
                        {
                            Match tm = Regex.Match(r[5].Substring(arrow + 2), @"^(\d+(?:\.\d+)?)x(\d+(?:\.\d+)?)mm$");
                            if (tm.Success)
                                std = FoldStandard(double.Parse(tm.Groups[1].Value, CultureInfo.InvariantCulture),
                                                   double.Parse(tm.Groups[2].Value, CultureInfo.InvariantCulture));
                        }
                        if (std == null) std = FoldStandard(r[5]);
                        if (std != null)
                        {
                            if (!cnt.ContainsKey(std)) cnt[std] = 1;
                            else cnt[std]++;
                        }
                    }
                }
                Dictionary<string, int> units = new Dictionary<string, int>();
                units["A0"] = 16; units["A1"] = 8; units["A2"] = 4; units["A3"] = 2; units["A4"] = 1;
                int a4 = 0;
                List<string> parts = new List<string>();
                List<string> order = new List<string> { "A0", "A1", "A2", "A3", "A4" };
                foreach (string key in order)
                {
                    if (!cnt.ContainsKey(key)) continue;
                    parts.Add(key + "x" + cnt[key]);
                    int u;
                    if (units.TryGetValue(key, out u)) a4 += u * cnt[key];
                }
                if (a4 > 0)
                {
                    sb.Append("\r\n纸张统计:,").Append(string.Join("；", parts.ToArray()))
                      .Append(",A4当量合计:,").Append(a4).Append("\r\n");
                    ed.WriteMessage("纸张统计: " + string.Join(" ", parts.ToArray()) + "（A4当量 " + a4 + " 张）\n");
                }
                string csvPath = Path.Combine(outDir, "图纸目录.csv");
                File.WriteAllText(csvPath, sb.ToString(), Encoding.UTF8);
                ed.WriteMessage("目录已导出: " + csvPath + "\n");
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("CSV 导出失败: " + ex.Message + "\n");
            }
        }

        string Csv(string s) { return "\"" + (s ?? "").Replace("\"", "\"\"") + "\""; }

        // 按纸张尺寸折算到 ISO A 系（取能容纳的最小标准，横竖均认，用于统计）
        string FoldStandard(string canonical)
        {
            if (canonical == null) return null;
            Match m = MediaRx.Match(canonical);
            if (!m.Success) return null;
            double w = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            double h = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            return FoldStandard(w, h);
        }

        // 尺寸重载：容差 3mm（加长幅/裁切后真实图幅常比名义 A 系大零点几毫米，1mm 容差会高估一档）
        string FoldStandard(double w, double h)
        {
            double[,] std = new double[,] { { 297, 210 }, { 420, 297 }, { 594, 420 }, { 841, 594 }, { 1189, 841 } };
            string[] names = new string[] { "A4", "A3", "A2", "A1", "A0" };
            double tol = 3.0;
            for (int i = 0; i < std.GetLength(0); i++)
                if ((w <= std[i, 0] + tol && h <= std[i, 1] + tol) || (w <= std[i, 1] + tol && h <= std[i, 0] + tol))
                    return names[i];
            return "A0";
        }

        // ---------- 选纸（静态，对话框预览共用） ----------
        // 能容纳的最小毫米纸张（含旋转判断），精确匹配时优待 full_bleed（无边距）
        // exact=false 时取最大纸张布满；clipRisk=纸张比图框略小需布满防裁切
        public static Media PickMedia(List<Media> medias, double nw, double nh, out int rot, out bool exact, out bool clipRisk)
        {
            Media best = null;
            int bestRot = 0;
            double bestArea = double.MaxValue;
            double tol = FitTol;
            foreach (Media m in medias)
            {
                if (m.W >= nw - tol && m.H >= nh - tol && m.W * m.H <= bestArea + 0.01)
                {
                    bool better = m.W * m.H < bestArea - 0.01 ||
                        (best == null || (!best.CanonicalName.Contains("full_bleed") && m.CanonicalName.Contains("full_bleed")));
                    if (better) { best = m; bestArea = m.W * m.H; bestRot = 0; }
                }
                if (m.W >= nh - tol && m.H >= nw - tol && m.W * m.H <= bestArea + 0.01)
                {
                    bool better = m.W * m.H < bestArea - 0.01 ||
                        (best == null || (!best.CanonicalName.Contains("full_bleed") && m.CanonicalName.Contains("full_bleed")));
                    if (better) { best = m; bestArea = m.W * m.H; bestRot = 90; }
                }
            }
            rot = bestRot;
            exact = best != null;
            clipRisk = false;
            if (!exact)
            {
                double maxA = 0;
                foreach (Media m in medias)
                    if (m.W * m.H > maxA) { maxA = m.W * m.H; best = m; }
                if(best!=null)rot=PlotGeometry.Rotation(nw,nh,best.W,best.H,null);
            }
            else if (rot == 90
                ? (best.H < nw - 0.01 || best.W < nh - 0.01)
                : (best.W < nw - 0.01 || best.H < nh - 0.01))
            {
                exact = false;
                clipRisk = true;
            }
            return best;
        }

        public static Media FixedMedia(List<Media> medias,string paper,double w,double h,out int rot,string direction=null)
        {
            rot=0;
            double sw,sh;
            switch(paper){case "A4":sw=210;sh=297;break;case "A3":sw=297;sh=420;break;case "A2":sw=420;sh=594;break;case "A1":sw=594;sh=841;break;case "A0":sw=841;sh=1189;break;default:return null;}
            Media best=null;
            foreach(Media m in medias){
                if(Math.Abs(Math.Min(m.W,m.H)-sw)>1.5||Math.Abs(Math.Max(m.W,m.H)-sh)>1.5) continue;
                if(best==null||(!best.CanonicalName.Contains("full_bleed")&&m.CanonicalName.Contains("full_bleed"))||(best.CanonicalName.Contains("full_bleed")==m.CanonicalName.Contains("full_bleed")&&PlotGeometry.Rotation(w,h,m.W,m.H,direction)==0&&PlotGeometry.Rotation(w,h,best.W,best.H,direction)!=0)) best=m;
            }
            if(best!=null) rot=PlotGeometry.Rotation(w,h,best.W,best.H,direction);
            return best;
        }
        // Autodesk SetPlotWindowArea expects DCS, not WCS. Use the live view target,
        // not the UCS origin or view center. Reject unsupported oblique/twisted views
        // rather than expanding the rectangle into adjacent sheets.
        Extents2d PlotWindowDcs(Document doc,double x1,double y1,double x2,double y2){
            using(var view=doc.Editor.GetCurrentView()){
                var v=view.ViewDirection;
                if(!PlotGeometry.AlignedTop(v.X,v.Y,v.Z,view.ViewTwist))
                    throw new System.Exception("当前视图不是世界坐标俯视图；请执行 PLAN 并选择 World，再打印，防止旋转视图截取邻图。");
                var m=Matrix3d.PlaneToWorld(v);
                m=Matrix3d.Displacement(view.Target-Point3d.Origin)*m;
                m=Matrix3d.Rotation(-view.ViewTwist,v,view.Target)*m;
                m=m.Inverse();
                var corners=new[]{new Point3d(x1,y1,0),new Point3d(x2,y1,0),new Point3d(x2,y2,0),new Point3d(x1,y2,0)};
                var xs=new double[4];var ys=new double[4];
                for(int i=0;i<4;i++){var q=corners[i].TransformBy(m);xs[i]=q.X;ys[i]=q.Y;}
                var box=PlotGeometry.Bounds(xs,ys);
                double tol=Math.Max(1e-6,Math.Max(x2-x1,y2-y1)*1e-7);
                if(Math.Abs(box[2]-box[0]-(x2-x1))>tol||Math.Abs(box[3]-box[1]-(y2-y1))>tol)
                    throw new System.Exception("打印窗口转换后尺寸不一致；已停止打印。");
                return new Extents2d(box[0],box[1],box[2],box[3]);
            }
        }

        // ---------- 单页设置构建（选纸+窗口+比例+校验；不含引擎提交） ----------
        PlotInfo BuildPage(PlotSettingsValidator val,
            Layout lay, FrameInfo f, int scale, List<Media> medias, Document doc, string ctb, double margin,
            out string mediaUsed, out double paperW, out double paperH, out double trueW, out double trueH,
            out int rotUsed, string device = DeviceName)
        {
            string step = "start";
            mediaUsed = "";
            paperW = paperH = trueW = trueH = 0;
            rotUsed = 0;
            try
            {
            double nw = (f.MaxX - f.MinX) / scale;
            double nh = (f.MaxY - f.MinY) / scale;
            double wMinX = f.MinX, wMinY = f.MinY, wMaxX = f.MaxX, wMaxY = f.MaxY;
            if (margin < 0)
            {
                // 负留白：图面向外扩，比例微调（纸张按扩后尺寸选）
                double ring = (-margin) * scale;
                wMinX -= ring; wMinY -= ring; wMaxX += ring; wMaxY += ring;
                nw = (wMaxX - wMinX) / scale;
                nh = (wMaxY - wMinY) / scale;
            }
            else if (margin > 0)
            {
                // 正留白：放大纸张保持比例
                nw += 2 * margin;
                nh += 2 * margin;
            }

            int rot;
            bool exact, clipRisk;
            bool fixedSheet = !string.IsNullOrEmpty(f.FixedPaper) || !string.IsNullOrEmpty(f.CanonicalPaper);
            Media best;
            if(fixedSheet) {
                                if(!string.IsNullOrEmpty(f.CanonicalPaper)){
                    best=medias.Find(m=>m.CanonicalName==f.CanonicalPaper);
                    rot=best!=null&&((best.W>best.H)!=(nw>nh))?90:0;
                }else best=FixedMedia(medias,f.FixedPaper,nw,nh,out rot,f.ForceOrientation);
                if(best==null) throw new System.Exception("找不到指定纸张 "+f.FixedPaper);
                if(f.ForceOrientation=="横向")rot=best.W>=best.H?0:90;
                else if(f.ForceOrientation=="纵向")rot=best.W<=best.H?0:90;
                exact=false; clipRisk=false;
            } else best=PickMedia(medias,nw,nh,out rot,out exact,out clipRisk);
            if (clipRisk)
                doc.Editor.WriteMessage("  [note] 图框略大于所选纸张(" + best.CanonicalName + ")，改按布满防裁切\n");
            else if (!exact && !fixedSheet)
                doc.Editor.WriteMessage("  [note] 图框超出最大纸张(" + best.CanonicalName + ")，按布满缩小输出\n");
            if (margin < 0) exact = false;   // 负留白语义=固定纸张调比例

            paperW = best.W; paperH = best.H; trueW = fixedSheet ? paperW : nw; trueH = fixedSheet ? paperH : nh;
            rotUsed = rot;

            // detached 覆盖设置（官方窗口打印范式），Validate 的匹配不会覆盖显式媒体
            step = "WCS-DCS";
            var plotWindow=PlotWindowDcs(doc,wMinX,wMinY,wMaxX,wMaxY);
            step = "new PlotSettings";
            PlotSettings po = new PlotSettings(lay.ModelType);
            step = "SetPlotConfigurationName";
            if(device!=DeviceName)po.CopyFrom(lay);
            val.SetPlotConfigurationName(po, device, device==DeviceName?null:best.CanonicalName);
            if(device!=DeviceName)val.RefreshLists(po);
            step = "SetCanonicalMediaName(" + best.CanonicalName + ")";
            val.SetCanonicalMediaName(po, best.CanonicalName);
            step = "SetPlotWindowArea";
            val.SetPlotWindowArea(po, plotWindow);
            step = "SetPlotType";
            val.SetPlotType(po, Autodesk.AutoCAD.DatabaseServices.PlotType.Window);
            step = "SetPlotOrigin";
            val.SetPlotOrigin(po, new Point2d(0, 0));
            step = "SetPlotRotation";
            val.SetPlotRotation(po, rot == 90 ? PlotRotation.Degrees090 : PlotRotation.Degrees000);
            step = "SetPlotCentered";
            val.SetPlotCentered(po, true);
            step = "SetPlotPaperUnits";
            val.SetPlotPaperUnits(po, PlotPaperUnit.Millimeters);
            if (exact)
            {
                StdScaleType sst;
                if (TryStdScaleType(scale, out sst))
                {
                    step = "SetUseStandardScale";
                    val.SetUseStandardScale(po, true);
                    step = "SetStdScaleType";
                    val.SetStdScaleType(po, sst);
                    step = "SetStdScale";
                    val.SetStdScale(po, 1.0 / scale);
                }
                else
                {
                    // 非标准比例（1:150/250/500/1000 等）：走自定义比例，
                    // 不再借道 StdScale1To1/1000To1 枚举（原 1000 映射方向相反，靠数值纠正，存在风险）
                    step = "SetCustomPrintScale";
                    val.SetUseStandardScale(po, false);
                    val.SetCustomPrintScale(po, new CustomScale(1.0, scale));   // 1 纸mm : n 图mm
                }
            }
            else
            {
                step = "SetUseStandardScale(fit)";
                val.SetUseStandardScale(po, true);   // 布满纸张
                step = "SetStdScaleType(fit)";
                val.SetStdScaleType(po, StdScaleType.ScaleToFit);
            }
            step = "misc-props";
            po.PlotHidden = false;
            po.PlotPlotStyles = ctb!=null;
            po.PrintLineweights = f.UseLineweights ?? true;

            if (ctb != null)
            {
                step = "StyleSheet(" + ctb + ")";
                val.SetCurrentStyleSheet(po, ctb);
            }

            step = "PlotInfo";
            PlotInfo pi = new PlotInfo();
            pi.Layout = lay.ObjectId;
            pi.OverrideSettings = po;
            step = "Validate";
            PlotInfoValidator piv = new PlotInfoValidator();
            piv.MediaMatchingPolicy = MatchingPolicy.MatchEnabled;
            try{
                piv.Validate(pi);
                if(device!=DeviceName){
                    step="MatchedMediaCheck";
                    var actual=pi.ValidatedSettings;
                    if(actual==null)throw new System.Exception("CAD未返回已验证打印设置");
                    if(!string.Equals(actual.PlotConfigurationName,device,StringComparison.OrdinalIgnoreCase))throw new System.Exception("匹配后的打印设备已改变："+actual.PlotConfigurationName);
                    var sz=actual.PlotPaperSize;
                    if(!PaperCatalog.SameSize(sz.X,sz.Y,best.W,best.H))
                        throw new System.Exception("CAD匹配纸张尺寸不符：要求 "+best.W.ToString("0.##")+"×"+best.H.ToString("0.##")+" mm，实际 "+sz.X.ToString("0.##")+"×"+sz.Y.ToString("0.##")+" mm；已阻止误打");
                    mediaUsed=actual.CanonicalMediaName;
                    doc.Editor.WriteMessage("\n已验证纸张："+mediaUsed+" ("+sz.X.ToString("0.##")+"×"+sz.Y.ToString("0.##")+" mm)");
                }else mediaUsed=best.CanonicalName;
            }catch{pi.Dispose();po.Dispose();throw;}
            return pi;
            }
            catch (System.Exception ex)
            {
                throw new System.Exception("[" + step + "] " + ex.Message, ex);
            }
        }

        // 引擎提交一页（lastPage：单文件多页时仅末页为 true）
        void EmitPage(PlotEngine pe, PlotInfo pi, bool lastPage)
        {
            pe.BeginPage(new PlotPageInfo(), pi, lastPage, null);
            pe.BeginGenerateGraphics(null);
            pe.EndGenerateGraphics(null);
            pe.EndPage(null);
        }

        static void csvRowPatch(object[] p, string paperSuffix)
        {
            string[] row = (string[])p[3];
            row[5] = row[5] + "->" + paperSuffix;
        }

        // PdfSharp 裁切：把打印页（内容精确比例居中）裁成真实图幅 —— ① 任意尺寸纸张的实现
        // rot：该页打印旋转角（0/90）。设置环境变量 EVAN_KEEP_ORIG=1 可保留裁切前的
        // 中间 PDF（*.orig.pdf），用于核对打印引擎在旋转页上的实际页面/内容形态
        static bool CropPdf(string file, double trueW, double trueH, double paperW, double paperH, int rot)
        {
            try
            {
                if (Environment.GetEnvironmentVariable("EVAN_KEEP_ORIG") == "1")
                {
                    try { File.Copy(file, file + ".orig.pdf", true); } catch { }
                }
                double pt = 72.0 / 25.4;   // mm → point
                PdfDocument doc = new PdfDocument();
                PdfPage page = doc.AddPage();
                page.Width = XUnit.FromMillimeter(trueW);
                page.Height = XUnit.FromMillimeter(trueH);
                XPdfForm form = XPdfForm.FromFile(file);
                XGraphics g = XGraphics.FromPdfPage(page);
                if (rot == 90)
                {
                    // 旋转页（accoreconsole 实测标定）：打印引擎在名义纸（paperW×paperH）上把
                    // 图面按 90° 转置居中放置——图面 X 轴 → 纸面 Y 轴(向下)，图面 Y 轴 → 纸面 X 轴(向右)，
                    // 占位为 trueH(宽) × trueW(高)。此处反转置回正：图面 (u,v) → 页面 (u, trueH−v)，
                    // 即先 RotateTransform(-90) 再平移。文字方向与位置已按实测校验（误差 <1pt）
                    double fx = (paperW - trueH) / 2.0 * pt;   // 占位区左上角（纸面坐标）
                    double fy = (paperH - trueW) / 2.0 * pt;
                    g.TranslateTransform(-fy, trueH * pt + fx);
                    g.RotateTransform(-90);
                    g.DrawImage(form, new XRect(0, 0, paperW * pt, paperH * pt));
                }
                else
                {
                    // 内容在原纸上居中：反向平移半个差值，MediaBox 裁掉余量（矢量无损）
                    double dx = -(paperW - trueW) / 2.0 * pt;
                    double dy = -(paperH - trueH) / 2.0 * pt;
                    g.DrawImage(form, new XRect(dx, dy, paperW * pt, paperH * pt));
                }
                g.Dispose();
                string tmp = file + ".crop.pdf";
                doc.Save(tmp);
                doc.Close();
                File.Delete(file);
                File.Move(tmp, file);
                return true;
            }
            catch { return false; }
        }

        // PdfSharp 合并逐页 PDF 为单文件，并按图号图名加书签；单页缺失只跳过不整体失败
        bool MergePdfs(List<object[]> todo, string mergedPath, string docTitle, out string error)
        {
            error = null;
            PdfDocument outDoc = null;
            List<PdfDocument> opened = new List<PdfDocument>();
            try
            {
                outDoc = new PdfDocument();
                outDoc.Info.Title = docTitle;
                outDoc.Info.Author = "Evan";
                foreach (object[] t in todo)
                {
                    string f = (string)t[0];
                    if (!File.Exists(f))
                    {
                        error = "缺页 " + (string)t[1] + ".pdf（该页可能出图失败），已跳过";
                        continue;
                    }
                    PdfDocument src = PdfReader.Open(f, PdfDocumentOpenMode.Import);
                    opened.Add(src);
                    PdfPage pg = outDoc.AddPage(src.Pages[0]);
                    outDoc.Outlines.Add((string)t[1], pg, true);
                }
                if (outDoc.PageCount == 0) { error = error ?? "无可用页面"; return false; }
                outDoc.Save(mergedPath);
                return true;
            }
            catch (System.Exception ex)
            {
                error = (error == null ? "" : error + "；") + ex.Message;
                return false;
            }
            finally
            {
                foreach (PdfDocument d in opened) { try { d.Close(); } catch { } }
                if (outDoc != null) { try { outDoc.Close(); } catch { } }
            }
        }

        // 实体所在图层是否可见（未冻结且未关闭）
        static bool LayerVisible(Transaction tr, Entity ent)
        {
            try
            {
                LayerTableRecord ltr = (LayerTableRecord)tr.GetObject(ent.LayerId, OpenMode.ForRead);
                return !ltr.IsFrozen && !ltr.IsOff;
            }
            catch { return true; }
        }

        static Dictionary<ObjectId, bool> _visCache = new Dictionary<ObjectId, bool>();

        // 实体是否真实可见：图层可见；块引用递归检查内部图形是否至少有一个可见元素
        bool IsActuallyVisible(Transaction tr, Entity ent)
        {
            try
            {
                if (!LayerVisible(tr, ent)) return false;
                BlockReference br = ent as BlockReference;
                if (br == null) return true;
                bool cached;
                if (_visCache.TryGetValue(br.BlockTableRecord, out cached)) return cached;
                _visCache[br.BlockTableRecord] = true;   // 防循环引用
                bool vis = false;
                BlockTableRecord btr = (BlockTableRecord)tr.GetObject(br.BlockTableRecord, OpenMode.ForRead);
                foreach (ObjectId id in btr)
                {
                    Entity e2 = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (e2 == null || e2 is AttributeDefinition) continue;
                    Extents3d ex; try { ex = e2.GeometricExtents; } catch { continue; }
                    if (IsActuallyVisible(tr, e2)) { vis = true; break; }
                }
                _visCache[br.BlockTableRecord] = vis;
                return vis;
            }
            catch { return true; }
        }

        // 模型空间实体外接框清单（一次遍历；可见性检查/EVANSPLIT 复用，避免 O(图框×实体) 反复取 extents）
        static List<EntBox> BuildEntityBoxes(Transaction tr, BlockTableRecord ms)
        {
            List<EntBox> list = new List<EntBox>();
            foreach (ObjectId id in ms)
            {
                Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (ent == null) continue;
                Extents3d ex;
                try { ex = ent.GeometricExtents; } catch { continue; }
                EntBox b = new EntBox();
                b.Id = id;
                b.MinX = ex.MinPoint.X; b.MinY = ex.MinPoint.Y;
                b.MaxX = ex.MaxPoint.X; b.MaxY = ex.MaxPoint.Y;
                list.Add(b);
            }
            return list;
        }

        // 窗口内可见实体计数（≥1 即有内容；0 = 空窗跳过）
        // 自动识别的图框排除图框实体自身（否则可见的空图框永远算"有内容"，
        // 会输出只有标题栏的近空页）；手选图框不排除（用户选它就是要打它）
        int CountVisibleInWindow(Transaction tr, List<EntBox> boxes, FrameInfo f)
        {
            foreach (EntBox b in boxes)
            {
                if (f.FromAuto && b.Id == f.SourceId) continue;
                if (b.MinX > f.MaxX || b.MaxX < f.MinX ||
                    b.MinY > f.MaxY || b.MaxY < f.MinY) continue;
                Entity ent = tr.GetObject(b.Id, OpenMode.ForRead) as Entity;
                if (ent == null) continue;
                if (IsActuallyVisible(tr, ent)) return 1;
            }
            return 0;
        }

        // 标准比例分母 → StdScaleType 枚举；返回 false = 无标准枚举（1:150/250/500/1000 等，
        // 由 BuildPage 走 SetCustomPrintScale 自定义比例。原 1000 → StdScale1000To1 映射方向相反，已移除）
        static bool TryStdScaleType(int n, out StdScaleType t)
        {
            switch (n)
            {
                case 1: t = StdScaleType.StdScale1To1; return true;
                case 2: t = StdScaleType.StdScale1To2; return true;
                case 4: t = StdScaleType.StdScale1To4; return true;
                case 5: t = StdScaleType.StdScale1To5; return true;
                case 8: t = StdScaleType.StdScale1To8; return true;
                case 10: t = StdScaleType.StdScale1To10; return true;
                case 16: t = StdScaleType.StdScale1To16; return true;
                case 20: t = StdScaleType.StdScale1To20; return true;
                case 30: t = StdScaleType.StdScale1To30; return true;
                case 40: t = StdScaleType.StdScale1To40; return true;
                case 50: t = StdScaleType.StdScale1To50; return true;
                case 100: t = StdScaleType.StdScale1To100; return true;
                default: t = StdScaleType.StdScale1To1; return false;
            }
        }

        // ---------- 图框收集 ----------
        List<FrameInfo> CollectFrames(Editor ed, Database db, Transaction tr, bool autoMode, string matchBlock=null,string matchLayer=null,BpPreferences prefs=null,bool offerManual=false,bool includeReview=false,FrameRules.Bounds region=null)
        {
            List<FrameInfo> frames = new List<FrameInfo>();
            // 只认模型空间实体：SelectAll/GetSelection 会跨布局拿到图纸空间实体，
            // 其外接框是纸面坐标，当成模型窗口打印会产出错位/空白页
            BlockTable bt0 = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            ObjectId msId = bt0[BlockTableRecord.ModelSpace];

            PromptSelectionResult res;
            if (autoMode||region!=null)
            {
                SelectionFilter filter = new SelectionFilter(new TypedValue[] {
                    new TypedValue((int)DxfCode.Start, "INSERT,LWPOLYLINE,POLYLINE,LINE")
                });
                res = ed.SelectAll();
            }
            else
            {
                res = ed.GetSelection();   // 手选：任意实体，取其外接框为图幅
            }
            if (res.Status != PromptStatus.OK) return frames;

            var contents=new List<FrameRules.Bounds>();
            var primitives=new List<FrameEngine.Primitive>();
            var library=LoadFrameLibrary(ed);
            var fingerprints=new Dictionary<ObjectId,string>();
            var prefs0=prefs??BpPreferences.Current;
            var looseLines=new List<Line>();
            foreach (SelectedObject so in res.Value)
            {
                if (so == null) continue;
                Entity ent = tr.GetObject(so.ObjectId, OpenMode.ForRead) as Entity;
                if (ent == null) continue;
                if (ent.OwnerId != msId) continue;
                if(region!=null){try{var ex0=ent.GeometricExtents;var b0=new FrameRules.Bounds(ex0.MinPoint.X,ex0.MinPoint.Y,ex0.MaxPoint.X-ex0.MinPoint.X,ex0.MaxPoint.Y-ex0.MinPoint.Y);if(!FrameRules.Contains(region,b0))continue;}catch{continue;}}
                try{
                    var eb=ent.GeometricExtents;var bb=new FrameRules.Bounds(eb.MinPoint.X,eb.MinPoint.Y,eb.MaxPoint.X-eb.MinPoint.X,eb.MaxPoint.Y-eb.MinPoint.Y);contents.Add(bb);
                    if(!(ent is DBText)&&!(ent is MText)&&!(ent is AttributeReference)&&!(ent is AttributeDefinition))
                        primitives.Add(new FrameEngine.Primitive(PrimitiveKind(ent),bb.X,bb.Y,bb.W,bb.H));
                }catch{}
                if(ent is Line ln){
                    if(matchBlock==null&&matchLayer==null)looseLines.Add(ln);
                    continue;
                }   // 跳过图纸空间实体

                bool baseline=true, border=false, namedFrame=false, learned=false; string kind="多段线",fingerprint=null;
                string fnum = null, ftitle = null;
                int frameScale = 0;
                BlockReference br = ent as BlockReference;
                if (br != null)
                {
                    string bn = EffectiveName(tr, br);
                    if(matchLayer!=null || (matchBlock!=null && !string.Equals(bn,matchBlock,StringComparison.OrdinalIgnoreCase)))continue;
                    if(matchBlock==null&&!prefs0.RecognizeBlocks)continue;
                    bool taught = matchBlock!=null || ListContainsI(Cfg.FrameBlocks, bn);

                    Extents3d bx;
                    try{bx=br.GeometricExtents;}catch{continue;}
                    int evidence=FrameRules.BlockRank(bn,bx.MaxPoint.X-bx.MinPoint.X,bx.MaxPoint.Y-bx.MinPoint.Y,taught);
                    kind="图块";
                    namedFrame=evidence>=3;
                    border=HasRectangleBorder(br);
                    baseline=evidence>=3||(evidence==0&&border);
                    if(!FrameRules.Shape(bx.MaxPoint.X-bx.MinPoint.X,bx.MaxPoint.Y-bx.MinPoint.Y))continue;
                    if(includeReview||library.Patterns.Count>0)fingerprint=BlockFingerprint(tr,br,fingerprints);
                    learned=library.Match(fingerprint);
                    if(!baseline&&!learned&&!includeReview)continue;
                    fnum = AttrByTags(tr, br, Cfg.NumberTags);
                    if (fnum == null)
                        fnum = AttrFind(tr, br, delegate(string tag)
                        {
                            return IsNumberTag(tag, tag.ToUpperInvariant());
                        });
                    ftitle = AttrByTags(tr, br, Cfg.NameTags);
                    if (ftitle == null)
                        ftitle = AttrFind(tr, br, delegate(string tag)
                        {
                            return IsNameTag(tag, tag.ToUpperInvariant());
                        });
                    string sval = AttrByTags(tr, br, Cfg.ScaleTags);
                    if (sval == null)
                        sval = AttrFind(tr, br, delegate(string tag)
                        {
                            string u = tag.ToUpperInvariant();
                            return tag.Contains("比例") || u.Contains("SCALE");
                        });
                    frameScale = ParseScaleText(sval);
                }
                else
                {
                    var pl=ent as Polyline;
                    var p2=ent as Polyline2d;
                    if(matchBlock!=null||!(pl!=null&&pl.Closed&&pl.NumberOfVertices>=4||p2!=null&&p2.Closed))continue;
                    if(matchLayer!=null&&!string.Equals(ent.Layer,matchLayer,StringComparison.OrdinalIgnoreCase))continue;
                    if(matchLayer==null&&!prefs0.RecognizeRectangles)continue;
                    try {
                        Extents3d tx = ent.GeometricExtents;
                        double area=pl!=null?pl.Area:p2.Area;
                        border=FrameRules.RectLike(tx.MaxPoint.X-tx.MinPoint.X, tx.MaxPoint.Y-tx.MinPoint.Y, area); if(!border)continue;
                    } catch { continue; }
                }
                Extents3d ex;
                try { ex = ent.GeometricExtents; }
                catch { continue; }   // 无外接框的实体（构造线等）
                if (!FrameRules.Shape(ex.MaxPoint.X - ex.MinPoint.X, ex.MaxPoint.Y - ex.MinPoint.Y)) continue;

                FrameInfo fi = new FrameInfo();
                fi.MinX = ex.MinPoint.X; fi.MinY = ex.MinPoint.Y;
                fi.MaxX = ex.MaxPoint.X; fi.MaxY = ex.MaxPoint.Y;
                fi.Number = fnum;
                fi.Title = ftitle;
                fi.Scale = frameScale;
                fi.SourceId = ent.Id;
                fi.FromAuto = autoMode; fi.FrameRank = br != null ? Math.Max(1,FrameRules.BlockRank(EffectiveName(tr,br),fi.MaxX-fi.MinX,fi.MaxY-fi.MinY,ListContainsI(Cfg.FrameBlocks,EffectiveName(tr,br)))) : 0;
                fi.Evidence=new FrameEvidence{Box=new FrameRules.Bounds(fi.MinX,fi.MinY,fi.MaxX-fi.MinX,fi.MaxY-fi.MinY),Kind=kind,Label=br!=null?EffectiveName(tr,br):kind,Fingerprint=fingerprint,Border=border,ExplicitName=namedFrame,Learned=learned,LegacyRecommended=baseline,ExplicitSelection=matchBlock!=null||matchLayer!=null};
                frames.Add(fi);
            }
            // Independent four-line rectangles, exact endpoint connections on XY plane.
            if(looseLines.Count>0&&prefs0.RecognizeLines){
                var segs=new List<FrameRules.Segment>();
                foreach(var ln in looseLines)segs.Add(new FrameRules.Segment(ln.StartPoint.X,ln.StartPoint.Y,ln.EndPoint.X,ln.EndPoint.Y));
                foreach(var rr in FrameRules.LineRectangles(segs))
                    frames.Add(new FrameInfo{MinX=rr[0],MinY=rr[1],MaxX=rr[2],MaxY=rr[3],FrameRank=2,FromAuto=false,SourceId=ObjectId.Null,Evidence=new FrameEvidence{Box=new FrameRules.Bounds(rr[0],rr[1],rr[2]-rr[0],rr[3]-rr[1]),Kind="散线",Label="散线矩形",Border=true,LegacyRecommended=true}});
            }
            if((includeReview||library.Patterns.Count>0)&&prefs0.RecognizeLines&&looseLines.Count>0){
                var segs=looseLines.Select(l=>new FrameRules.Segment(l.StartPoint.X,l.StartPoint.Y,l.EndPoint.X,l.EndPoint.Y));
                bool limited;var topology=FrameEngine.StitchedCandidates(segs,out limited);
                foreach(var rr in topology){
                    var b=new FrameRules.Bounds(rr[0],rr[1],rr[2]-rr[0],rr[3]-rr[1]);
                    if(!FrameRules.HasInteriorContent(b,contents)||frames.Any(f=>FrameRules.Contains(f.Evidence.Box,b)&&FrameRules.Contains(b,f.Evidence.Box)))continue;
                    frames.Add(new FrameInfo{MinX=rr[0],MinY=rr[1],MaxX=rr[2],MaxY=rr[3],FrameRank=2,SourceId=ObjectId.Null,Evidence=new FrameEvidence{Box=b,Kind="拼接拓扑",Label="新拼接候选",Border=true}});
                }
                if(limited)ed.WriteMessage("\n散线拓扑候选达到计算上限，可缩小框选区域或手动补选。\n");
            }
            if(includeReview||library.Patterns.Count>0)foreach(var f in frames){
                var e=f.Evidence;
                if(e.Kind=="图块"||!e.Border||!FrameRules.HasInteriorContent(e.Box,contents))continue;
                e.Fingerprint=FrameEngine.PerimeterFingerprint(e.Box,primitives);
                e.Learned=library.Match(e.Fingerprint);
            }
            int candidateCount=frames.Count;
            frames=FrameEngine.Resolve(frames,f=>f.Evidence,f=>f.FrameRank,contents,includeReview,library);
            ed.WriteMessage("\nEvan 2.1.4: 推荐 "+frames.Count(f=>f.Evidence.Recommended)+" 张，待确认 "+frames.Count(f=>!f.Evidence.Recommended)+" 张（原始候选 "+candidateCount+"）。\n");
            if(frames.Count==0&&offerManual){
                var options=new PromptKeywordOptions("\n未识别外框。是否手动逐张指定打印窗口？[Yes/No] <No>: ");
                options.Keywords.Add("Yes");options.Keywords.Add("No");options.Keywords.Default="No";options.AllowNone=true;
                var ans=ed.GetKeywords(options);
                if(ans.Status==PromptStatus.OK&&ans.StringResult=="Yes")return ManualWindows(ed);
            }            return frames;
        }

        List<FrameInfo> ManualWindows(Editor ed){
            var frames=new List<FrameInfo>();
            while(true){
                var p=new PromptPointOptions("\n指定第 "+(frames.Count+1)+" 张图纸的第一个角点（回车结束）："){AllowNone=true};
                var a=ed.GetPoint(p);
                if(a.Status==PromptStatus.None)break;
                if(a.Status!=PromptStatus.OK){frames.Clear();break;}
                var b=ed.GetCorner(new PromptCornerOptions("\n指定对角点：",a.Value));
                if(b.Status!=PromptStatus.OK){frames.Clear();break;}
                var ucs=ed.CurrentUserCoordinateSystem;
                var pt1=a.Value.TransformBy(ucs);var pt2=b.Value.TransformBy(ucs);
                var f=new FrameInfo{MinX=Math.Min(pt1.X,pt2.X),MinY=Math.Min(pt1.Y,pt2.Y),MaxX=Math.Max(pt1.X,pt2.X),MaxY=Math.Max(pt1.Y,pt2.Y),FromAuto=false,SourceId=ObjectId.Null};
                if(f.MaxX-f.MinX>1e-6&&f.MaxY-f.MinY>1e-6){f.UserConfirmed=true;frames.Add(f);}
            }
            DropContained(frames);return frames;
        }
        FrameLibrary LoadFrameLibrary(Editor ed){
            try{return FrameLibrary.Load();}catch(System.Exception ex){ed.WriteMessage("\n图框库读取失败，本次不使用学习记录："+ex.Message);return new FrameLibrary();}
        }
        string PrimitiveKind(Entity ent){
            string k=ent.GetType().Name;
            if(ent is Line l){double dx=l.EndPoint.X-l.StartPoint.X,dy=l.EndPoint.Y-l.StartPoint.Y;k+=":"+Math.Sign(dx*dy);}
            if(ent is Polyline p){k+=":"+p.NumberOfVertices+":"+p.Closed;}
            return k;
        }
        string BlockFingerprint(Transaction tr,BlockReference br,Dictionary<ObjectId,string> cache){
            try{
                ObjectId id=br.BlockTableRecord;
                if(cache.TryGetValue(id,out string known))return known;
                var b=(BlockTableRecord)tr.GetObject(id,OpenMode.ForRead);
                var a=new List<FrameEngine.Primitive>();
                foreach(ObjectId eid in b){
                    var ent=tr.GetObject(eid,OpenMode.ForRead) as Entity;
                    if(ent==null||ent is DBText||ent is MText||ent is AttributeDefinition)continue;
                    try{var e=ent.GeometricExtents;a.Add(new FrameEngine.Primitive(PrimitiveKind(ent),e.MinPoint.X,e.MinPoint.Y,e.MaxPoint.X-e.MinPoint.X,e.MaxPoint.Y-e.MinPoint.Y));}catch{}
                    if(a.Count>20000)break;
                }
                var sig=FrameEngine.Fingerprint(a);cache[id]=sig;return sig;
            }catch{return null;}
        }
        bool ReviewCandidates(Editor ed,ref List<FrameInfo> frames){
            List<FrameInfo> selected=null;
            while(true){
                using(var review=new CandidateReview(frames,selected)){
                    using(var marks=new FrameMarks()){
                        review.MarksChanged+=marks.Refresh;
                        review.FocusChanged+=marks.Focus;
                        try{ed.SetImpliedSelection(new ObjectId[0]);}catch{}
                        Application.ShowModalDialog(review);
                    }
                    if(review.DialogResult==System.Windows.Forms.DialogResult.OK){
                        frames=review.Selected;
                        foreach(var f in frames)f.UserConfirmed=true;
                        return true;
                    }
                    if(review.DialogResult!=System.Windows.Forms.DialogResult.Retry)return false;
                    selected=review.Selected??new List<FrameInfo>();
                    if(review.AddWindow){
                        var extra=ManualWindows(ed);
                        frames.AddRange(extra);selected.AddRange(extra);
                    }else if(review.Learn){
                        SaveLearning(ed,selected);
                    }else if(review.Manage){ShowLibrary(ed);}
                }
            }
        }
        void ShowLibrary(Editor ed){
            try{using(var f=new LibraryForm(FrameLibrary.Load()))Application.ShowModalDialog(f);}
            catch(System.Exception ex){ed.WriteMessage("\n图框库无法打开："+ex.Message);}
        }
        [CommandMethod("EVANLIBRARY",CommandFlags.Modal)]
        public void BpLibrary(){var d=Application.DocumentManager.MdiActiveDocument;if(d!=null)ShowLibrary(d.Editor);}
        // Only accept generic blocks with a real rectangular outer border; no arbitrary block extents.
        bool HasRectangleBorder(BlockReference br)
        {
            try{
                Extents3d bx=br.GeometricExtents;
                double bw=bx.MaxPoint.X-bx.MinPoint.X,bh=bx.MaxPoint.Y-bx.MinPoint.Y;
                if(!FrameRules.Shape(bw,bh))return false;
                var segments=new List<FrameRules.Segment>();
                bool IsOuter(double x,double y,double w,double h){
                    double eps=Math.Max(bw,bh)*.06;
                    return w>=bw*.90&&h>=bh*.90&&Math.Abs(x-bx.MinPoint.X)<=eps&&Math.Abs(y-bx.MinPoint.Y)<=eps;
                }
                bool Scan(BlockReference block,int depth){
                    if(depth>3)return false;
                    var parts=new DBObjectCollection();
                    try{
                        block.Explode(parts);
                        foreach(DBObject ob in parts){
                            if(ob is BlockReference nested){if(Scan(nested,depth+1))return true;}
                            else if(ob is Line ln)segments.Add(new FrameRules.Segment(ln.StartPoint.X,ln.StartPoint.Y,ln.EndPoint.X,ln.EndPoint.Y));
                            else if(ob is Polyline pl&&pl.Closed&&pl.NumberOfVertices>=4){
                                var e=pl.GeometricExtents;double w=e.MaxPoint.X-e.MinPoint.X,h=e.MaxPoint.Y-e.MinPoint.Y;
                                if(IsOuter(e.MinPoint.X,e.MinPoint.Y,w,h)&&FrameRules.RectLike(w,h,pl.Area))return true;
                            }
                            else if(ob is Polyline2d p2&&p2.Closed){
                                var e=p2.GeometricExtents;double w=e.MaxPoint.X-e.MinPoint.X,h=e.MaxPoint.Y-e.MinPoint.Y;
                                if(IsOuter(e.MinPoint.X,e.MinPoint.Y,w,h)&&FrameRules.RectLike(w,h,p2.Area))return true;
                            }
                        }
                    }catch{}finally{foreach(DBObject ob in parts)ob.Dispose();}
                    return false;
                }
                if(Scan(br,0))return true;
                foreach(var r in FrameRules.LineRectangles(segments))if(IsOuter(r[0],r[1],r[2]-r[0],r[3]-r[1]))return true;
            }catch{}
            return false;
        }
        void DropContained(List<FrameInfo> frames)
        {
            if(frames.Count>0&&frames.All(f=>f.UserConfirmed))return;
            var kept = FrameRules.MixedOuterOrder(frames,f=>f.MinX,f=>f.MinY,f=>f.MaxX-f.MinX,f=>f.MaxY-f.MinY,f=>f.FrameRank);
            frames.Clear(); frames.AddRange(kept);
        }
        string EffectiveName(Transaction tr, BlockReference br)
        {
            // 动态块取原始块名（匿名 *U 名称不含关键字，会漏识别）
            ObjectId id = br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord;
            BlockTableRecord btr = tr.GetObject(id, OpenMode.ForRead) as BlockTableRecord;
            return btr == null ? "" : btr.Name;
        }

        // "TK" 需左侧为词边界（TK_A1/TK841 命中；STACK/OUTKIT 等子串不再误伤）
        static Regex TkRx = new Regex(@"(?:^|[^A-Za-z])TK", RegexOptions.IgnoreCase);

        bool IsFrameName(string name)
        {
            if (name == null || name.Length == 0) return false;
            string u = name.ToUpperInvariant();
            return name.Contains("图框") || TkRx.IsMatch(name)
                || u.Contains("FRAME") || u.Contains("TITLEBLOCK") || name.Contains("标题栏");
        }

        // 图号/图名标签判定（CollectFrames 兜底扫描与 EVANTEACH 分类共用）
        // 图号排除 TITLE/NAME（DRAWINGTITLE 不再被误归为图号）；"NO" 仅匹配词尾（NOTES 不再误归，DWGNO/SHEETNO 仍命中）
        static bool IsNumberTag(string tag, string u)
        {
            if (tag.Contains("图号")) return true;
            if (u.Contains("TITLE") || u.Contains("NAME") || tag.Contains("图名")) return false;
            return u.Contains("DWG") || u.EndsWith("NO", StringComparison.Ordinal);
        }

        static bool IsNameTag(string tag, string u)
        {
            return tag.Contains("图名") || u.Contains("SHEET") || u.Contains("TITLE");
        }

        // 从图框属性取文件名：优先 图号 → 图名 → SHEET/编号
        // 按配置标签精确匹配取值（大小写不敏感）
        string AttrByTags(Transaction tr, BlockReference br, List<string> tags)
        {
            if (tags == null) return null;
            foreach (string want in tags)
            {
                foreach (ObjectId id in br.AttributeCollection)
                {
                    AttributeReference ar = tr.GetObject(id, OpenMode.ForRead) as AttributeReference;
                    if (ar == null) continue;
                    if (string.Equals(ar.Tag, want, StringComparison.OrdinalIgnoreCase))
                    {
                        string v = ar.TextString == null ? "" : ar.TextString.Trim();
                        if (v.Length > 0) return v;
                    }
                }
            }
            return null;
        }

        // 按谓词扫描属性标签，取第一个非空值
        string AttrFind(Transaction tr, BlockReference br, Predicate<string> match)
        {
            foreach (ObjectId id in br.AttributeCollection)
            {
                AttributeReference ar = tr.GetObject(id, OpenMode.ForRead) as AttributeReference;
                if (ar == null || ar.Tag == null) continue;
                if (!match(ar.Tag)) continue;
                string v = ar.TextString == null ? "" : ar.TextString.Trim();
                if (v.Length > 0) return v;
            }
            return null;
        }

        // 解析比例分母：接受 1:100 / 1：100 / 1/100 / 100；无效返回 0（用全局）
        static Regex ScaleRx = new Regex(@"^1\s*[:：/]\s*(\d+)$");

        int ParseScaleText(string v)
        {
            if (v == null) return 0;
            v = v.Trim();
            if (v.Length == 0) return 0;
            Match m = ScaleRx.Match(v);
            int n;
            if (m.Success)
            {
                // TryParse：属性值异常（如超长数字）不再抛 OverflowException 中断整批
                if (int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)
                    && n >= 1 && n <= 100000) return n;
            }
            else if (int.TryParse(v, out n) && n >= 1 && n <= 100000) return n;
            return 0;
        }

        static bool ListContainsI(List<string> list, string s)
        {
            foreach (string t in list)
                if (string.Equals(t, s, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static bool TagMatch(List<string> tags, string tag)
        {
            return ListContainsI(tags, tag);
        }

        // 黑白样式查找（只查一次）
        string FindCtb(PlotSettingsValidator val)
        {
            try
            {
                foreach (string s in val.GetPlotStyleSheetList())
                    if (string.Equals(s, "monochrome.ctb", StringComparison.OrdinalIgnoreCase)) return s;
            }
            catch { }
            return null;
        }

        // ---------- 纸张表 ----------
        static Regex MediaRx = new Regex(@"(\d+(?:\.\d+)?)_x_(\d+(?:\.\d+)?)");

        Media ParseMedia(string name)
        {
            if (name == null || !name.ToUpperInvariant().EndsWith("MM)")) return null;
            Match m = MediaRx.Match(name);
            if (!m.Success) return null;
            Media md = new Media();
            md.CanonicalName = name;
            md.W = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            md.H = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            return md;
        }

        List<Media> ParseMediaList(StringCollection names)
        {
            List<Media> list = new List<Media>();
            if (names == null) return list;
            foreach (string n in names)
            {
                Media md = ParseMedia(n);
                if (md != null) list.Add(md);
            }
            return list;
        }

        static readonly HashSet<string> ReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        string Sanitize(string s)
        {
            char[] bad = Path.GetInvalidFileNameChars();
            string r = s.Trim();
            foreach (char c in bad) r = r.Replace(c, '_');
            r = r.TrimEnd('.', ' ');   // Windows 文件名不允许以点/空格结尾
            string stem = r.Split('.')[0];
            if (ReservedNames.Contains(stem)) r = "_" + r;   // CON/NUL 等保留名前加下划线
            if (r.Length > MaxNameLen) r = r.Substring(0, MaxNameLen).TrimEnd('.', ' ');
            return r.Length == 0 ? "Sheet" : r;
        }

        // 默认输出目录：DWG 所在目录；未保存图纸（无路径）回退到"我的文档"，
        // 避免相对路径落到 AutoCAD 当前工作目录（安装目录/随机位置）
        static string DefaultOutDir(Database db, string sub)
        {
            string dir = null;
            try { dir = Path.GetDirectoryName(db.Filename); } catch { }
            if (string.IsNullOrEmpty(dir))
                dir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            return Path.Combine(dir, sub);
        }
    }
}

































