using System;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;
using System.Threading.Tasks;
using System.IO;
using System.Text.RegularExpressions;
namespace Evan {
 internal sealed class PrintRow {
  public FrameInfo Frame;public bool Checked,Removed;public string PdfPaper;public int Copies;public Dictionary<string,string> DevicePapers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
 }
 internal sealed class PrintSession {
  public readonly List<PrintRow> Rows=new List<PrintRow>();
  public string Mode,Device,Style,PdfStyle,PhysicalStyle,Direction,PdfDefault,PhysicalDefault,OutDir,Filter="全部类型",PaperFilter="全部图幅";
  public bool Mono,Lineweights,Collate,OpenResult,ShowLow,Remember=true;
  public int Scale,Copies;public bool Blocks,Rects,Lines;
  public readonly Dictionary<string,Task<List<PaperChoice>>> Pending=new Dictionary<string,Task<List<PaperChoice>>>();
  public bool Physical=>Mode=="纸张";
  public PrintSession(IEnumerable<FrameInfo> frames,string outDir,bool physical,BpPreferences p,PaperPrefs pp){
   Mode=physical?"纸张":p.Merge?"合并PDF":"独立PDF";Device=pp.Device;PhysicalStyle=pp.Style;PdfStyle=p.PdfStyle;Style=physical?PhysicalStyle:PdfStyle;Direction=physical?pp.Direction:p.Orientation;
   PdfDefault=p.Paper;PhysicalDefault=pp.Paper;OutDir=outDir;Mono=p.Mono;Lineweights=physical?pp.Lineweights:p.Lineweights;Collate=pp.Collate;OpenResult=p.OpenResult;
   Scale=Compat.Clamp(p.Scale,1,100000);Copies=Compat.Clamp(pp.Copies,1,99);Blocks=p.RecognizeBlocks;Rects=p.RecognizeRectangles;Lines=p.RecognizeLines;
   foreach(var f in frames)Add(f,f.Evidence==null||f.Evidence.Recommended);
  }
  public void Add(FrameInfo f,bool check){Rows.Add(new PrintRow{Frame=f,Checked=check,PdfPaper=PdfDefault,Copies=Copies});}
  public static readonly string[] PdfSizes={"A4","A3","A2","A1","A0","按比例选纸"};
  public static string Recommend(FrameInfo f){
   string n=f.Evidence?.Label??"";
   var m=Regex.Match(n.Trim(),@"^(?:ISO[\s_-]*)?A([0-4])(?:$|[\s_\-（(横竖纵直加图])",RegexOptions.IgnoreCase);
   if(m.Success)return "A"+m.Groups[1].Value;
   if(f.Scale<=0)return null;
   double w=Math.Min(f.MaxX-f.MinX,f.MaxY-f.MinY)/f.Scale,h=Math.Max(f.MaxX-f.MinX,f.MaxY-f.MinY)/f.Scale;
   double[][] sizes={new[]{841d,1189d},new[]{594d,841d},new[]{420d,594d},new[]{297d,420d},new[]{210d,297d}};
   for(int i=0;i<sizes.Length;i++)if(Math.Abs(w/sizes[i][0]-1)<=.05&&Math.Abs(h/sizes[i][1]-1)<=.05)return "A"+i;
   return null;
  }
  public static string Kind(FrameInfo f)=>f.Evidence?.Kind??"手动";
  public List<PrintRow> Visible(){
   return Rows.Where(r=>!r.Removed&&(ShowLow||r.Checked||r.Frame.Evidence==null||r.Frame.Evidence.Recommended||r.Frame.Evidence.Score>=45))
   .Where(r=>Filter=="全部类型"||Filter=="已勾选"&&r.Checked||Filter=="待确认"&&r.Frame.Evidence!=null&&!r.Frame.Evidence.Recommended||Filter==Kind(r.Frame))
   .Where(r=>PaperFilter=="全部图幅"||PaperFilter==(Recommend(r.Frame)??"未知图幅")).ToList();
  }
  public void Sort(string mode){
   var a=Rows.ToList();
   if(mode=="从左到右")a=a.OrderBy(r=>r.Frame.MinX).ThenByDescending(r=>r.Frame.MaxY).ToList();
   else if(mode=="从上到下")a=a.OrderByDescending(r=>r.Frame.MaxY).ThenBy(r=>r.Frame.MinX).ToList();
   else if(mode=="按图幅")a=a.OrderBy(r=>Recommend(r.Frame)??"Z").ThenBy(r=>r.Frame.MinX).ToList();
   else a=FrameEngine.SortRows(a,r=>r.Frame.MinX,r=>r.Frame.MinY,r=>r.Frame.MaxY-r.Frame.MinY);
   Rows.Clear();Rows.AddRange(a);
  }
  public void Move(PrintRow row,int delta){
   var visible=Visible();int i=visible.IndexOf(row),j=i+delta;if(i<0||j<0||j>=visible.Count)return;
   int a=Rows.IndexOf(row),b=Rows.IndexOf(visible[j]);Rows[a]=visible[j];Rows[b]=row;
  }
  public string PaperFor(PrintRow row,List<PaperChoice> media){
   if(!Physical)return row.PdfPaper;
   if(row.DevicePapers.TryGetValue(Device??"",out var label))return media.Any(m=>m.Label==label)?label:null;
   var p=media.FirstOrDefault(m=>m.Id==PhysicalDefault||m.Label==PhysicalDefault)??media.FirstOrDefault(m=>PaperCatalog.Standard(m.Label)=="A3")??media.FirstOrDefault(m=>PaperCatalog.Standard(m.Label)=="A4")??media.FirstOrDefault();
   if(p!=null)row.DevicePapers[Device??""]=p.Label;return p?.Label;
  }
  public BpPreferences PdfPrefs()=>new BpPreferences{Paper=PdfDefault,Orientation=Direction,Scale=Scale,Mono=PrintStyleRules.IsMono(PdfStyle),PdfStyle=PdfStyle,Merge=Mode=="合并PDF",Lineweights=Lineweights,OpenResult=OpenResult,RecognizeBlocks=Blocks,RecognizeRectangles=Rects,RecognizeLines=Lines};
  public PaperPrefs PhysicalPrefs(List<PaperChoice> media)=>new PaperPrefs{Device=Device,Paper=media.FirstOrDefault(m=>m.Label==PhysicalDefault||m.Id==PhysicalDefault)?.Id??PhysicalDefault,Style=PhysicalStyle,Direction=Direction,Copies=Copies,Lineweights=Lineweights,Collate=Collate};
 }
 internal sealed class UnifiedPrintForm:Form {
  readonly PrintSession session;readonly Func<string,List<PaperChoice>> cache,query;readonly List<string> styles;
  readonly DataGridView grid;readonly ComboBox mode,device,style,orientation,uniform,filter,paperFilter,sort;readonly NumericUpDown scale,copies;
  readonly CheckBox low,weights,collate,remember,open;readonly TextBox folder;readonly Label status,summary;readonly Button start,refresh,applyCopies;
  readonly List<PaperChoice> media=new List<PaperChoice>();
  List<PrintRow> visible=new List<PrintRow>();bool updating,loading;int generation;
  public event Action<IList<FrameInfo>,ISet<FrameInfo>> MarksChanged;public event Action<FrameInfo> FocusChanged;
  public List<PrintRow> Selected;public List<PaperJob> Jobs;public PaperPrefs PaperSettings;public FrameInfo PreviewFrame;
  public string ActionName;
  public UnifiedPrintForm(PrintSession s,List<string> devices,List<string> styles,Func<string,List<PaperChoice>> cache,Func<string,List<PaperChoice>> query){
   session=s;this.styles=styles;this.cache=cache;this.query=query;
   Text="Evan 2.1.4 · 批量打印";ClientSize=new Size(1080,650);MinimumSize=new Size(1000,600);Font=new Font("Microsoft YaHei UI",9);AutoScaleMode=AutoScaleMode.Dpi;StartPosition=FormStartPosition.Manual;
   var area=Screen.PrimaryScreen.WorkingArea;Location=new Point(area.Left+12,area.Top+110);
   var top=new FlowLayoutPanel{Dock=DockStyle.Top,Height=80,Padding=new Padding(8),WrapContents=true};
   top.Controls.Add(new Label{Text="红框已选 / 橙框未选；仅打印当前筛选中的勾选项",AutoSize=true,Margin=new Padding(3,7,12,3)});
   filter=Combo(new[]{"全部类型","已勾选","待确认","图块","多段线","散线","拼接拓扑","手动"},112);Select(filter,s.Filter,"全部类型");top.Controls.Add(filter);
   paperFilter=Combo(new[]{"全部图幅","A0","A1","A2","A3","A4","未知图幅"},100);Select(paperFilter,s.PaperFilter,"全部图幅");top.Controls.Add(paperFilter);
   sort=Combo(new[]{"按行从左到右","从左到右","从上到下","按图幅"},128);top.Controls.Add(sort);sort.SelectedIndex=0;
   Button Add(FlowLayoutPanel p,string label,Action action){var b=new Button{Text=label,AutoSize=true,Height=29};b.Click+=delegate{action();};p.Controls.Add(b);return b;}
   Add(top,"排序",()=>{if(!Commit())return;s.Sort(sort.Text);Rebuild();});
   low=new CheckBox{Text="显示低分候选",Checked=s.ShowLow,AutoSize=true};top.Controls.Add(low);
   Add(top,"全选可见",()=>{if(!Commit())return;foreach(var r in visible)r.Checked=true;Rebuild();});
   Add(top,"全不选",()=>{if(!Commit())return;foreach(var r in visible)r.Checked=false;Rebuild();});
   Add(top,"恢复推荐",()=>{if(!Commit())return;foreach(var r in s.Rows){r.Removed=false;r.Checked=r.Frame.Evidence==null||r.Frame.Evidence.Recommended;}Rebuild();});
   Add(top,"↑",()=>MoveRow(-1));Add(top,"↓",()=>MoveRow(1));
   grid=new DataGridView{Dock=DockStyle.Fill,AllowUserToAddRows=false,AllowUserToDeleteRows=false,RowHeadersVisible=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,SelectionMode=DataGridViewSelectionMode.FullRowSelect,MultiSelect=false,BackgroundColor=SystemColors.Window,EditMode=DataGridViewEditMode.EditOnEnter};
   grid.Columns.Add(new DataGridViewCheckBoxColumn{Name="Use",HeaderText="打印",FillWeight=7});
   foreach(var c in new[]{new[]{"Id","序号","7"},new[]{"Kind","图框类型","17"},new[]{"Size","图面尺寸","17"},new[]{"Hint","建议图幅","9"}})grid.Columns.Add(new DataGridViewTextBoxColumn{Name=c[0],HeaderText=c[1],ReadOnly=true,FillWeight=int.Parse(c[2])});
   grid.Columns.Add(new DataGridViewButtonColumn{Name="Preview",HeaderText="预览",Text="定位",UseColumnTextForButtonValue=true,FillWeight=8});
   grid.Columns.Add(new DataGridViewComboBoxColumn{Name="Paper",HeaderText="打印纸张",ValueType=typeof(string),FillWeight=22});
   grid.Columns.Add(new DataGridViewTextBoxColumn{Name="Copies",HeaderText="份数",FillWeight=7});
   grid.Columns.Add(new DataGridViewButtonColumn{Name="Delete",HeaderText="删除",Text="×",UseColumnTextForButtonValue=true,FillWeight=7});
   foreach(DataGridViewColumn c in grid.Columns)c.SortMode=DataGridViewColumnSortMode.NotSortable;
   grid.DataError+=delegate(object o,DataGridViewDataErrorEventArgs e){e.ThrowException=false;if(!updating)status.Text="纸张值无效，请重新选择。";};
   grid.CurrentCellDirtyStateChanged+=delegate{if(grid.IsCurrentCellDirty)grid.CommitEdit(DataGridViewDataErrorContexts.Commit);};
   grid.EditingControlShowing+=delegate(object o,DataGridViewEditingControlShowingEventArgs e){if(e.Control is ComboBox cb){cb.SelectionChangeCommitted-=CommitCombo;cb.SelectionChangeCommitted+=CommitCombo;}};
   grid.CellValueChanged+=delegate(object o,DataGridViewCellEventArgs e){if(updating||e.RowIndex<0)return;ReadRow(grid.Rows[e.RowIndex]);if(e.ColumnIndex==0)Notify();UpdateSummary();};
   grid.CurrentCellChanged+=delegate{if(!updating)FocusChanged?.Invoke((grid.CurrentRow?.Tag as PrintRow)?.Frame);};
   grid.CellContentClick+=delegate(object o,DataGridViewCellEventArgs e){if(e.RowIndex<0||e.ColumnIndex<0||!Commit())return;var row=grid.Rows[e.RowIndex].Tag as PrintRow;if(row==null)return;
    string c=grid.Columns[e.ColumnIndex].Name;if(c=="Preview"){PreviewFrame=row.Frame;Retry("preview");}else if(c=="Delete"){row.Removed=true;row.Checked=false;Rebuild();}};
   grid.CellValidating+=delegate(object o,DataGridViewCellValidatingEventArgs e){if(updating||e.RowIndex<0||e.ColumnIndex!=grid.Columns["Copies"].Index||!s.Physical)return;if(!int.TryParse(Convert.ToString(e.FormattedValue),out int n)||n<1||n>99){e.Cancel=true;grid.Rows[e.RowIndex].ErrorText="份数须为1–99";}else grid.Rows[e.RowIndex].ErrorText="";};
   var options=new TableLayoutPanel{Dock=DockStyle.Bottom,Height=184,ColumnCount=4,RowCount=4,Padding=new Padding(8)};
   options.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,78));options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,56));options.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,86));options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,44));for(int i=0;i<4;i++)options.RowStyles.Add(new RowStyle(SizeType.Percent,25));
   void Put(string label,Control c,int x,int y){options.Controls.Add(new Label{Text=label,AutoSize=true,Anchor=AnchorStyles.Left},x,y);c.Dock=DockStyle.Fill;options.Controls.Add(c,x+1,y);}
   mode=Combo(new[]{"纸张","独立PDF","合并PDF"});Select(mode,s.Mode,"合并PDF");device=Combo(devices);Select(device,s.Device,"");s.Device=device.Text;
   style=Combo(styles);s.PdfStyle=PrintStyleRules.Initial(styles,s.PdfStyle,s.Mono);s.PhysicalStyle=PrintStyleRules.Initial(styles,s.PhysicalStyle,true);SelectStyle();
   orientation=Combo(new[]{"自动","横向","纵向"});Select(orientation,s.Direction,"自动");uniform=Combo(Array.Empty<string>(),155);
   scale=new NumericUpDown{Minimum=1,Maximum=100000,Value=s.Scale,Width=95};copies=new NumericUpDown{Minimum=1,Maximum=99,Value=s.Copies,Width=62};
   weights=new CheckBox{Text="打印线宽",Checked=s.Lineweights,AutoSize=true};collate=new CheckBox{Text="逐份打印",Checked=s.Collate,AutoSize=true};open=new CheckBox{Text="完成后打开",Checked=s.OpenResult,AutoSize=true};remember=new CheckBox{Text="记住设置",Checked=s.Remember,AutoSize=true};
   Put("输出方式",mode,0,0);Put("打印方向",orientation,2,0);
   Put("打印设备",device,0,1);Put("打印样式",style,2,1);
   var p1=new FlowLayoutPanel{WrapContents=false};p1.Controls.Add(uniform);Add(p1,"应用纸张",ApplyUniform);Add(p1,"自动推荐",ApplyRecommended);Put("统一纸张",p1,0,2);
   var p2=new FlowLayoutPanel{WrapContents=false};p2.Controls.Add(copies);applyCopies=Add(p2,"应用份数",()=>{if(!Commit())return;s.Copies=(int)copies.Value;foreach(var r in visible)r.Copies=s.Copies;Rebuild();});p2.Controls.Add(new Label{Text="比例1:",AutoSize=true,Margin=new Padding(4,6,0,0)});p2.Controls.Add(scale);Put("份数/比例",p2,2,2);
   folder=new TextBox{Text=s.OutDir??"",Width=280};var p3=new FlowLayoutPanel{WrapContents=false};p3.Controls.Add(folder);Add(p3,"浏览",()=>{using(var d=new FolderBrowserDialog{SelectedPath=folder.Text})if(d.ShowDialog(this)==DialogResult.OK)folder.Text=d.SelectedPath;});Put("PDF目录",p3,0,3);
   var p4=new FlowLayoutPanel{WrapContents=true};p4.Controls.AddRange(new Control[]{weights,collate,open});Put("选项",p4,2,3);
   var bottom=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=108,Padding=new Padding(7),WrapContents=true};
   Add(bottom,"补选窗口",()=>Retry("add"));Add(bottom,"学习已勾选",()=>Retry("learn"));Add(bottom,"排除当前图框",()=>{if(grid.CurrentRow?.Tag is PrintRow rr){PreviewFrame=rr.Frame;Retry("reject");}});Add(bottom,"图框库",()=>Retry("library"));Add(bottom,"恢复原视图",()=>Retry("restore"));
   refresh=Add(bottom,"刷新纸张",async()=>await LoadMedia(true));
   remember.Margin=new Padding(5,7,6,0);bottom.Controls.Add(remember);start=Add(bottom,"开始打印",StartPrint);var cancel=Add(bottom,"取消",()=>{DialogResult=DialogResult.Cancel;Close();});cancel.DialogResult=DialogResult.Cancel;cancel.CausesValidation=false;CancelButton=cancel;
   summary=new Label{AutoSize=true,Margin=new Padding(5,8,3,0)};status=new Label{AutoSize=true,ForeColor=Color.DimGray,Margin=new Padding(5,8,3,0)};bottom.Controls.Add(summary);bottom.SetFlowBreak(summary,true);bottom.Controls.Add(status);
   Controls.Add(grid);Controls.Add(options);Controls.Add(bottom);Controls.Add(top);
   filter.SelectedIndexChanged+=delegate{if(!Commit())return;s.Filter=filter.Text;Rebuild();};paperFilter.SelectedIndexChanged+=delegate{if(!Commit())return;s.PaperFilter=paperFilter.Text;Rebuild();};low.CheckedChanged+=delegate{if(!Commit())return;s.ShowLow=low.Checked;Rebuild();};
   mode.SelectedIndexChanged+=async delegate{if(!Commit())return;SaveUi();s.Mode=mode.Text;SelectStyle();await LoadMedia(false);};device.SelectedIndexChanged+=async delegate{if(!Commit())return;s.Device=device.Text;if(s.Physical)await LoadMedia(false);};
   Shown+=async delegate{await LoadMedia(false);};FormClosed+=delegate{generation++;};
   Configure();Rebuild();
  }
  static ComboBox Combo(IEnumerable<string> values,int width=145){var c=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=width};foreach(var s in values)c.Items.Add(s);return c;}
  static void Select(ComboBox c,string prefer,string fallback){int i=c.Items.IndexOf(prefer??"");if(i<0)i=c.Items.IndexOf(fallback??"");if(i<0&&c.Items.Count>0)i=0;c.SelectedIndex=i;}
  void CommitCombo(object o,EventArgs e){if(grid.CurrentCell?.OwningColumn.Name=="Paper"){grid.NotifyCurrentCellDirty(true);grid.CommitEdit(DataGridViewDataErrorContexts.Commit);}}
  void ReadRow(DataGridViewRow row){
   if(!(row.Tag is PrintRow r))return;r.Checked=row.Cells["Use"].Value is bool b&&b;
   var p=Convert.ToString(row.Cells["Paper"].Value);if(!string.IsNullOrWhiteSpace(p)){if(session.Physical)r.DevicePapers[session.Device??""]=p;else r.PdfPaper=p;}
   if(session.Physical&&int.TryParse(Convert.ToString(row.Cells["Copies"].Value),out int n)&&n>=1&&n<=99)r.Copies=n;
  }
  bool Commit(){if(!grid.EndEdit())return false;foreach(DataGridViewRow row in grid.Rows)ReadRow(row);return true;}
  void SelectStyle(){
   style.Items.Clear();foreach(var n in styles)style.Items.Add(n);
   var name=session.Physical?session.PhysicalStyle:session.PdfStyle;
   if(!string.IsNullOrEmpty(name)&&!style.Items.Contains(name))style.Items.Add(name);
   Select(style,name,PrintStyleRules.None);
   session.Style=style.Text;
  }
  void SaveUi(){session.Direction=orientation.Text;session.Style=style.Text;if(session.Physical)session.PhysicalStyle=style.Text;else session.PdfStyle=style.Text;session.OutDir=folder.Text.Trim();session.Scale=(int)scale.Value;session.Copies=(int)copies.Value;session.Lineweights=weights.Checked;session.Collate=collate.Checked;session.OpenResult=open.Checked;session.Remember=remember.Checked;}
  void Configure(){
   bool p=session.Physical;device.Enabled=p;style.Enabled=true;copies.Enabled=p;applyCopies.Enabled=p;collate.Enabled=p;folder.Enabled=!p;open.Enabled=!p;scale.Enabled=!p;refresh.Enabled=p&&!loading;grid.Columns["Copies"].ReadOnly=!p;grid.Columns["Paper"].ReadOnly=loading;grid.ReadOnly=loading;
  }
  async Task LoadMedia(bool force){
   int seq=++generation;media.Clear();loading=false;
   if(!session.Physical){status.Text="PDF每图一页；指定纸张适合页面；按比例选纸使用比例参数。";Configure();Rebuild();return;}
   if(string.IsNullOrWhiteSpace(session.Device)){status.Text="未发现实体打印机，可切换PDF。";Configure();Rebuild();return;}
   var saved=cache(session.Device);string dev=session.Device;
   if(!force&&saved.Count>0){SetMedia(saved);status.Text="使用本地纸张缓存";Configure();Rebuild();return;}
   loading=true;status.Text="后台读取纸张（最多等待5秒）";Configure();Rebuild();
   try{
    if(!session.Pending.TryGetValue(dev,out var work)||work.IsCompleted){work=Task.Run(()=>query(dev));session.Pending[dev]=work;}
    var result=await Task.WhenAny(work,Task.Delay(5000));
    if(IsDisposed||Disposing||seq!=generation)return;
    if(result==work){SetMedia(await work);status.Text="纸张列表已更新";}else{SetMedia(saved);status.Text=saved.Count>0?"驱动超时，保留缓存":"驱动超时，请刷新或切换设备";}
   }catch(Exception ex){if(IsDisposed||Disposing||seq!=generation)return;SetMedia(saved);status.Text="驱动读取失败："+ex.Message;}
   finally{if(!IsDisposed&&!Disposing&&seq==generation){loading=false;Configure();Rebuild();}}
  }
  void SetMedia(IEnumerable<PaperChoice> a){media.Clear();media.AddRange(a.GroupBy(m=>m.Label,StringComparer.OrdinalIgnoreCase).Select(g=>g.First()));}
  void Rebuild(){
   updating=true;try{
    grid.Rows.Clear();visible=session.Visible();
    var col=(DataGridViewComboBoxColumn)grid.Columns["Paper"];col.Items.Clear();uniform.Items.Clear();
    var labels=session.Physical?media.Select(m=>m.Label).ToArray():PrintSession.PdfSizes;
    foreach(var n in labels){col.Items.Add(n);uniform.Items.Add(n);}
    Select(uniform,session.Physical?media.FirstOrDefault(m=>m.Id==session.PhysicalDefault||m.Label==session.PhysicalDefault)?.Label:session.PdfDefault,session.Physical?media.FirstOrDefault(m=>PaperCatalog.Standard(m.Label)=="A3")?.Label:"A4");
    for(int i=0;i<visible.Count;i++){var r=visible[i];var f=r.Frame;string paper=session.PaperFor(r,media);if(!labels.Contains(paper))paper=null;
     int j=grid.Rows.Add(r.Checked,i+1,PrintSession.Kind(f)+(string.IsNullOrEmpty(f.Evidence?.Label)?"":" / "+f.Evidence.Label),string.Format("{0:0.##} × {1:0.##}",f.MaxX-f.MinX,f.MaxY-f.MinY),PrintSession.Recommend(f)??"未知",null,paper,session.Physical?r.Copies:1,null);
     grid.Rows[j].Tag=r;grid.Rows[j].Cells["Kind"].ToolTipText=f.Evidence?.Reason??"手动窗口";
    }
   }finally{updating=false;}
   Notify();UpdateSummary();
  }
  void Notify(){MarksChanged?.Invoke(visible.Select(r=>r.Frame).ToList(),new HashSet<FrameInfo>(visible.Where(r=>r.Checked).Select(r=>r.Frame)));}
  void UpdateSummary(){int n=visible.Count(r=>r.Checked),hidden=session.Rows.Count(r=>!r.Removed&&r.Checked)-n;summary.Text="当前 "+visible.Count+" 张 / 勾选 "+n+" 张"+(session.Physical?" / "+visible.Where(r=>r.Checked).Sum(r=>r.Copies)+" 份":"")+(hidden>0?" / 筛选外已选 "+hidden+" 张（不打印）":"");start.Enabled=n>0&&!loading&&(!session.Physical||media.Count>0);}
  void MoveRow(int delta){if(!Commit())return;var r=grid.CurrentRow?.Tag as PrintRow;if(r==null)return;session.Move(r,delta);Rebuild();foreach(DataGridViewRow row in grid.Rows)if(ReferenceEquals(row.Tag,r)){grid.CurrentCell=row.Cells["Id"];break;}}
  void ApplyUniform(){if(!Commit()||uniform.SelectedIndex<0)return;string p=uniform.Text;if(session.Physical)session.PhysicalDefault=p;else session.PdfDefault=p;foreach(var r in visible){if(session.Physical)r.DevicePapers[session.Device??""]=p;else r.PdfPaper=p;}Rebuild();}
  void ApplyRecommended(){if(!Commit())return;int changed=0,miss=0;foreach(var r in visible){string n=PrintSession.Recommend(r.Frame);if(n==null){miss++;continue;}if(session.Physical){var p=media.FirstOrDefault(m=>PaperCatalog.Standard(m.Label)==n);if(p==null){miss++;continue;}r.DevicePapers[session.Device??""]=p.Label;}else r.PdfPaper=n;changed++;}Rebuild();status.Text="推荐纸张已应用 "+changed+" 张；"+miss+" 张未知或设备不支持，保留原纸张。";}
  void Retry(string action){if(!Commit())return;SaveUi();Selected=visible.Where(r=>r.Checked).ToList();ActionName=action;DialogResult=DialogResult.Retry;Close();}
  public bool ReadJobs(){
   if(!Commit()||loading)return false;SaveUi();Selected=visible.Where(r=>r.Checked).ToList();if(Selected.Count==0||PrintStyleRules.Find(styles,style.Text)==null)return false;
   Jobs=new List<PaperJob>();
   if(session.Physical){if(string.IsNullOrWhiteSpace(session.Device)||style.SelectedIndex<0)return false;for(int i=0;i<Selected.Count;i++){var r=Selected[i];var p=media.FirstOrDefault(m=>m.Label==session.PaperFor(r,media));if(p==null||r.Copies<1||r.Copies>99)return false;Jobs.Add(new PaperJob{Index=i,Copies=r.Copies,Paper=p});}PaperSettings=session.PhysicalPrefs(media);if(string.IsNullOrWhiteSpace(PaperSettings.Paper)||!media.Any(m=>m.Id==PaperSettings.Paper))PaperSettings.Paper=Jobs[0].Paper.Id;session.PhysicalDefault=PaperSettings.Paper;}
   else if(string.IsNullOrWhiteSpace(session.OutDir)||Selected.Any(r=>!PrintSession.PdfSizes.Contains(r.PdfPaper)))return false;
   return true;
  }
  void StartPrint(){
   if(!ReadJobs()){MessageBox.Show(this,"请检查图纸、纸张、份数、打印样式及输出路径。若样式不可用，请重新选择。");return;}
   int hidden=session.Rows.Count(r=>!r.Removed&&r.Checked)-Selected.Count;
   bool overlap=Selected.Any(r=>Selected.Any(q=>!ReferenceEquals(r,q)&&FrameEngine.Overlap(Box(r.Frame),Box(q.Frame))>.8));
   string note="输出 "+Selected.Count+" 张"+(session.Physical?"，共 "+Jobs.Sum(j=>j.Copies)+" 份至 "+session.Device:"至 "+session.OutDir)+(hidden>0?"\n筛选外 "+hidden+" 张已勾选图纸不会打印。":"")+(overlap?"\n存在重叠图框，可能重复打印。":"");
   if(session.Physical||hidden>0||overlap){if(MessageBox.Show(this,note+"\n确认继续？","确认打印",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;}
   DialogResult=DialogResult.OK;Close();
  }
  static FrameRules.Bounds Box(FrameInfo f)=>new FrameRules.Bounds(f.MinX,f.MinY,f.MaxX-f.MinX,f.MaxY-f.MinY);
 }
}














