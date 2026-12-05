using System;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;
using System.IO;
#if !NETFRAMEWORK
using System.Text.Json;
#endif
using System.Threading.Tasks;
namespace Evan {
public class PaperChoice {
 public string Id{get;set;} public string Label{get;set;} public double W{get;set;} public double H{get;set;}
 public override string ToString()=>Label;
}
public class PaperJob {
 public int Index,Copies;public PaperChoice Paper;
}
public class PaperPrefs {
 public string Device{get;set;}=""; public string Paper{get;set;}="";public string Style{get;set;}="monochrome.ctb";public string Direction{get;set;}="自动";public int Copies{get;set;}=1;public bool Lineweights{get;set;}=true;public bool Collate{get;set;}=true;
 static string Location=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Evan","paper-settings.json");
 public static PaperPrefs Load(){try{return JsonSerializer.Deserialize<PaperPrefs>(File.ReadAllText(Location))??new PaperPrefs();}catch{return new PaperPrefs();}}
 public void Save(){Directory.CreateDirectory(Path.GetDirectoryName(Location));File.WriteAllText(Location,JsonSerializer.Serialize(this,new JsonSerializerOptions{WriteIndented=true}));}
}
public class BpPaperForm:Form {
 readonly List<double[]> frames;readonly Func<string,List<PaperChoice>> query;readonly PaperPrefs saved;
 ComboBox device,paper,style,orientation;NumericUpDown copies;CheckBox lineweights,collate;DataGridView grid;Label summary;Button start; Button refresh; Label status; bool loading; int generation; readonly Func<string,List<PaperChoice>> cache; readonly Dictionary<string,Task<List<PaperChoice>>> pending=new();List<PaperChoice> media=new List<PaperChoice>();
 public List<PaperJob> Jobs;public PaperPrefs Settings;
 public BpPaperForm(List<double[]> frames,List<string> devices,List<string> styles,Func<string,List<PaperChoice>> query,PaperPrefs saved=null,Func<string,List<PaperChoice>> cache=null){
 this.frames=frames;this.query=query;this.cache=cache??(_=>new List<PaperChoice>());this.saved=saved??PaperPrefs.Load();
 Text="Evan-批打到纸张 | v2.1.4";ClientSize=new Size(850,510);MinimumSize=new Size(760,460);StartPosition=FormStartPosition.CenterScreen;Font=new Font("Microsoft YaHei UI",9);AutoScaleMode=AutoScaleMode.Dpi;
 var top=new FlowLayoutPanel{Dock=DockStyle.Top,Height=45,Padding=new Padding(8),WrapContents=false};
 top.Controls.Add(new Label{Text="有效图框："+frames.Count+" 张",AutoSize=true,Margin=new Padding(4,8,18,0)});
 status=new Label{Text="读取本地纸张配置",AutoSize=true,Margin=new Padding(0,8,0,0)};top.Controls.Add(status);
 grid=new DataGridView{Dock=DockStyle.Fill,AllowUserToAddRows=false,AllowUserToDeleteRows=false,RowHeadersVisible=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,SelectionMode=DataGridViewSelectionMode.FullRowSelect,BackgroundColor=SystemColors.Window,EditMode=DataGridViewEditMode.EditOnEnter};
 grid.Columns.Add(new DataGridViewCheckBoxColumn{Name="Use",HeaderText="打印",FillWeight=9});
 grid.Columns.Add(new DataGridViewTextBoxColumn{Name="Number",HeaderText="序号",ReadOnly=true,FillWeight=9});
 grid.Columns.Add(new DataGridViewTextBoxColumn{Name="Size",HeaderText="图面尺寸",ReadOnly=true,FillWeight=23});
 grid.Columns.Add(new DataGridViewComboBoxColumn{Name="Paper",HeaderText="纸张",ValueType=typeof(string),FillWeight=42,DisplayStyle=DataGridViewComboBoxDisplayStyle.DropDownButton});
 grid.Columns.Add(new DataGridViewTextBoxColumn{Name="Copies",HeaderText="份数",FillWeight=12});
 foreach(DataGridViewColumn c in grid.Columns)c.SortMode=DataGridViewColumnSortMode.NotSortable;
 grid.DataError+=delegate(object s,DataGridViewDataErrorEventArgs e){e.ThrowException=false;if(!loading)status.Text="纸张选择无效，请重新选择。";};
 for(int i=0;i<frames.Count;i++)grid.Rows.Add(true,i+1,string.Format("{0:0.##} × {1:0.##}",frames[i][0],frames[i][1]),null,Compat.Clamp(this.saved.Copies,1,99));
 grid.CurrentCellDirtyStateChanged+=delegate{if(grid.IsCurrentCellDirty)grid.CommitEdit(DataGridViewDataErrorContexts.Commit);};
  grid.CellValueChanged+=delegate{UpdateSummary();};
 grid.EditingControlShowing+=delegate(object sender,DataGridViewEditingControlShowingEventArgs e){
  if(e.Control is ComboBox cb){cb.SelectionChangeCommitted-=CommitPaper;cb.SelectionChangeCommitted+=CommitPaper;}
 };
 var opts=new TableLayoutPanel{Dock=DockStyle.Bottom,Height=126,ColumnCount=4,RowCount=3,Padding=new Padding(8)};
 opts.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,78));opts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,56));opts.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,84));opts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,44));
 for(int i=0;i<3;i++)opts.RowStyles.Add(new RowStyle(SizeType.Percent,33.33F));
 device=Combo(devices);style=Combo(styles);orientation=Combo(new[]{"自动","横向","纵向"});paper=Combo(Array.Empty<string>());
 copies=new NumericUpDown{Minimum=1,Maximum=99,Value=Compat.Clamp(this.saved.Copies,1,99),Width=62};
 lineweights=new CheckBox{Text="打印线宽",AutoSize=true,Checked=this.saved.Lineweights};collate=new CheckBox{Text="逐份打印",AutoSize=true,Checked=this.saved.Collate};
 Add(opts,"打印设备",device,0,0);Add(opts,"打印样式",style,2,0);
 var paperPanel=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false};paper.Width=180;paperPanel.Controls.Add(paper);var allPaper=new Button{Text="统一纸张",AutoSize=true};paperPanel.Controls.Add(allPaper);allPaper.Click+=delegate{if(paper.SelectedItem is PaperChoice p){grid.EndEdit();foreach(DataGridViewRow r in grid.Rows)r.Cells["Paper"].Value=p.Label;}};
 Add(opts,"统一纸张",paperPanel,0,1);Add(opts,"纸张方向",orientation,2,1);
 var cp=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false};cp.Controls.Add(copies);var allCopies=new Button{Text="统一份数",AutoSize=true};cp.Controls.Add(allCopies);allCopies.Click+=delegate{foreach(DataGridViewRow r in grid.Rows)r.Cells["Copies"].Value=(int)copies.Value;};
 Add(opts,"打印份数",cp,0,2);var flags=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false};flags.Controls.Add(lineweights);flags.Controls.Add(collate);opts.Controls.Add(flags,2,2);opts.SetColumnSpan(flags,2);
 var bottom=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=50,FlowDirection=FlowDirection.RightToLeft,Padding=new Padding(8),WrapContents=false};
 start=new Button{Text="打印",Width=104,Height=30};var cancel=new Button{Text="取消",Width=82,Height=30,DialogResult=DialogResult.Cancel};var check=new Button{Text="检查设置",Width=90,Height=30};summary=new Label{AutoSize=true,Margin=new Padding(12,8,12,0)};
 bottom.Controls.Add(cancel);bottom.Controls.Add(start);bottom.Controls.Add(check);refresh=new Button{Text="刷新纸张",Width=86,Height=30};bottom.Controls.Add(refresh);bottom.Controls.Add(summary);refresh.Click+=async delegate{await LoadPaper(true);};CancelButton=cancel;
 check.Click+=delegate{if(ReadJobs())MessageBox.Show(this,"设备："+Settings.Device+"\n共 "+Jobs.Sum(j=>j.Copies)+" 张纸；当前仅检查窗口设置，未发送打印。","检查设置");};
 start.Click+=delegate{if(!ReadJobs())return;if(MessageBox.Show(this,"确认发送至 "+Settings.Device+"？\n共 "+Jobs.Sum(j=>j.Copies)+" 张纸。","确认实体打印",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;try{Settings.Save();}catch{} DialogResult=DialogResult.OK;Close();};
 Controls.Add(grid);Controls.Add(opts);Controls.Add(bottom);Controls.Add(top);
 Select(style,this.saved.Style,"monochrome.ctb");Select(orientation,this.saved.Direction,"自动");
 Select(device,this.saved.Device,"");device.SelectedIndexChanged+=async delegate{await LoadPaper(false);}; Shown+=async delegate{await LoadPaper(false);};
 if(device.SelectedIndex<0)UpdateSummary();
 }
 void CommitPaper(object sender,EventArgs e){
  if(grid.CurrentCell!=null&&grid.CurrentCell.OwningColumn.Name=="Paper"&&sender is ComboBox cb&&cb.SelectedItem is string){
   grid.NotifyCurrentCellDirty(true);grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
  }
 }
 static ComboBox Combo(IEnumerable<string> values){var c=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Fill};foreach(var s in values)c.Items.Add(s);return c;}
 static void Select(ComboBox c,string preferred,string fallback){int i=c.Items.IndexOf(preferred);if(i<0)i=c.Items.IndexOf(fallback);if(i<0&&c.Items.Count>0)i=0;c.SelectedIndex=i;}
 static void Add(TableLayoutPanel p,string label,Control c,int col,int row){p.Controls.Add(new Label{Text=label,AutoSize=true,Anchor=AnchorStyles.Left},col,row);p.Controls.Add(c,col+1,row);}
 async Task LoadPaper(bool force){
  string dev=device.Text;if(string.IsNullOrWhiteSpace(dev))return;
  int seq=++generation;
  var previous=grid.Rows.Cast<DataGridViewRow>().Select(r=>Convert.ToString(r.Cells["Paper"].Value)).ToArray();
  string oldDevice=Convert.ToString(grid.Tag);
  grid.EndEdit();loading=true;grid.Columns["Paper"].ReadOnly=true;start.Enabled=false;refresh.Enabled=false;status.Text="读取本地纸张配置…";
  try{
   var a=cache(dev);
   if(!force&&a.Count>0){ApplyPapers(dev,a,oldDevice==dev?previous:null);status.Text="已加载本地纸张缓存 · 可直接选择";return;}
   status.Text="正在读取打印驱动（可取消窗口，不会阻塞 CAD 界面）";
   if(!pending.TryGetValue(dev,out var work)||work.IsCompleted){work=Task.Run(()=>query(dev));pending[dev]=work;}
   var winner=await Task.WhenAny(work,Task.Delay(5000));
   if(IsDisposed||Disposing||seq!=generation)return;
   if(winner==work){ApplyPapers(dev,await work,oldDevice==dev?previous:null);status.Text="纸张列表已更新";}
   else if(a.Count>0){ApplyPapers(dev,a,oldDevice==dev?previous:null);status.Text="驱动响应超时，保留本地缓存";}
   else{ApplyPapers(dev,new List<PaperChoice>(),null);status.Text="驱动响应超时；可切换设备或刷新重试";}
  }catch(Exception e){
   if(IsDisposed||Disposing||seq!=generation)return;
   var a=cache(dev);ApplyPapers(dev,a,oldDevice==dev?previous:null);status.Text=a.Count>0?"驱动暂不可用，使用本地缓存":"纸张读取失败："+e.Message;
  }finally{if(!IsDisposed&&!Disposing&&seq==generation){loading=false;grid.Columns["Paper"].ReadOnly=false;refresh.Enabled=true;UpdateSummary();}}
 }
 void ApplyPapers(string dev,List<PaperChoice> a,string[] previous){
  grid.EndEdit();grid.Tag=dev;paper.Items.Clear();
  media=a.GroupBy(m=>m.Label,StringComparer.OrdinalIgnoreCase).Select(g=>g.First()).ToList();
  var col=(DataGridViewComboBoxColumn)grid.Columns["Paper"];
  foreach(DataGridViewRow row in grid.Rows)row.Cells["Paper"].Value=null;
  col.Items.Clear();
  foreach(var m in media){col.Items.Add(m.Label);paper.Items.Add(m);}
  var def=media.FirstOrDefault(m=>m.Id==saved.Paper||m.Label==saved.Paper)??media.FirstOrDefault(m=>PaperCatalog.Standard(m.Label)=="A3")??media.FirstOrDefault(m=>PaperCatalog.SameSize(m.W,m.H,297,420))??media.FirstOrDefault(m=>PaperCatalog.Standard(m.Label)=="A4")??media.FirstOrDefault();
  if(def!=null){
   paper.SelectedItem=def;
   foreach(DataGridViewRow row in grid.Rows){
    string old=previous!=null&&row.Index<previous.Length?previous[row.Index]:null;
    row.Cells["Paper"].Value=media.Any(m=>m.Label==old)?old:def.Label;
   }
  }
 }
 void UpdateSummary(){if(summary==null||start==null)return;int n=0,c=0;foreach(DataGridViewRow r in grid.Rows){if(r.Cells["Use"].Value is bool b&&b){n++;if(int.TryParse(Convert.ToString(r.Cells["Copies"].Value),out int i))c+=i;}}summary.Text="选中 "+n+" 张 / 共 "+c+" 份";start.Enabled=!loading&&n>0&&media.Count>0&&device.SelectedIndex>=0;}
 bool ReadJobs(){
  if(loading)return false;grid.EndEdit();Jobs=new List<PaperJob>();
  foreach(DataGridViewRow r in grid.Rows){if(!(r.Cells["Use"].Value is bool b&&b))continue;var m=media.FirstOrDefault(x=>x.Label==Convert.ToString(r.Cells["Paper"].Value));if(m==null||!int.TryParse(Convert.ToString(r.Cells["Copies"].Value),out int n)||n<1||n>99){MessageBox.Show(this,"第 "+(r.Index+1)+" 行纸张或份数无效（1–99）。");return false;}Jobs.Add(new PaperJob{Index=r.Index,Paper=m,Copies=n});}
  if(Jobs.Count==0||device.SelectedIndex<0||style.SelectedIndex<0)return false;
  Settings=new PaperPrefs{Device=device.Text,Paper=(paper.SelectedItem as PaperChoice)?.Id??Jobs[0].Paper.Id,Style=style.Text,Direction=orientation.Text,Copies=(int)copies.Value,Lineweights=lineweights.Checked,Collate=collate.Checked};return true;
 }
}
}















