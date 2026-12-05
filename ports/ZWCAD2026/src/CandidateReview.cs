using System;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;
namespace Evan {
 internal sealed class CandidateReview:Form {
  readonly List<FrameInfo> frames; readonly DataGridView grid; readonly CheckBox showAll;
  readonly HashSet<FrameInfo> selected=new HashSet<FrameInfo>();
  readonly List<FrameInfo> visible=new List<FrameInfo>(); bool refreshing;
  public event Action<IList<FrameInfo>,ISet<FrameInfo>> MarksChanged; public event Action<FrameInfo> FocusChanged;
  public List<FrameInfo> Selected;public bool AddWindow;public bool Learn;public bool Manage;public bool Negative;
  public CandidateReview(List<FrameInfo> items,IEnumerable<FrameInfo> initial=null,bool teaching=false){
   frames=items;foreach(var f in initial??items.Where(f=>f.Evidence==null||f.Evidence.Recommended))selected.Add(f);
   Text=teaching?"Evan 2.1.4 · 框选图框学习":"Evan 2.1.4 · 图框识别确认";StartPosition=FormStartPosition.Manual;ClientSize=new Size(790,455);Location=new Point(Screen.PrimaryScreen.WorkingArea.Left+16,Screen.PrimaryScreen.WorkingArea.Top+130);MinimumSize=new Size(690,360);Font=new Font("Microsoft YaHei UI",9);AutoScaleMode=AutoScaleMode.Dpi;
   var top=new FlowLayoutPanel{Dock=DockStyle.Top,Height=52,Padding=new Padding(8)};
   top.Controls.Add(new Label{Text=teaching?"只勾选真实外框后保存；若候选难找，点击指定外框。":"推荐 "+items.Count(f=>f.Evidence==null||f.Evidence.Recommended)+" 张；红框已选，橙框未选。编号与图上一致。",AutoSize=true});
   showAll=new CheckBox{Text="显示低分候选",AutoSize=true};top.Controls.Add(showAll);
   grid=new DataGridView{Dock=DockStyle.Fill,AllowUserToAddRows=false,AllowUserToDeleteRows=false,RowHeadersVisible=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,SelectionMode=DataGridViewSelectionMode.FullRowSelect,BackgroundColor=SystemColors.Window};
   grid.Columns.Add(new DataGridViewCheckBoxColumn{Name="Use",HeaderText=teaching?"学习":"打印",FillWeight=10});
   foreach(var c in new[]{new[]{"Id","编号","10"},new[]{"Type","类型","14"},new[]{"Size","尺寸","22"},new[]{"Score","评分","10"},new[]{"Why","判断依据","44"}})grid.Columns.Add(new DataGridViewTextBoxColumn{Name=c[0],HeaderText=c[1],ReadOnly=true,FillWeight=int.Parse(c[2])});
   foreach(DataGridViewColumn c in grid.Columns)c.SortMode=DataGridViewColumnSortMode.NotSortable;
   grid.CurrentCellDirtyStateChanged+=delegate{if(grid.IsCurrentCellDirty)grid.CommitEdit(DataGridViewDataErrorContexts.Commit);};
   grid.CellValueChanged+=delegate(object sender,DataGridViewCellEventArgs e){if(refreshing||e.RowIndex<0||e.ColumnIndex!=0)return;var row=grid.Rows[e.RowIndex];if(row.Tag is FrameInfo f){if(row.Cells[0].Value is bool b&&b)selected.Add(f);else selected.Remove(f);NotifyMarks();}};
   showAll.CheckedChanged+=delegate{RefreshRows();};
   grid.CurrentCellChanged+=delegate{if(!refreshing)FocusChanged?.Invoke(grid.CurrentRow?.Tag as FrameInfo);};
   Shown+=delegate{NotifyMarks();};
   var bottom=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=48,Padding=new Padding(6),WrapContents=false};
   Button Add(string title,Action action){var b=new Button{Text=title,AutoSize=true,Height=30};b.Click+=delegate{action();};bottom.Controls.Add(b);return b;}
   void Finish(){grid.EndEdit();Selected=visible.Where(f=>selected.Contains(f)).ToList();}
   Add("恢复推荐",()=>{selected.Clear();foreach(var f in frames.Where(f=>f.Evidence==null||f.Evidence.Recommended))selected.Add(f);RefreshRows();});
   Add(teaching?"指定外框":"补选窗口",()=>{Finish();AddWindow=true;DialogResult=DialogResult.Retry;Close();});
   if(!teaching)Add("学习已勾选",()=>{Finish();Learn=true;DialogResult=DialogResult.Retry;Close();});
   if(!teaching)Add("图框库",()=>{Finish();Manage=true;DialogResult=DialogResult.Retry;Close();});
   if(teaching){
    Add("全不选",()=>{selected.Clear();RefreshRows();});
    Add("保存排除样本",()=>{Finish();if(Selected.Count==0)return;Negative=true;DialogResult=DialogResult.OK;Close();});
    Add("保存图框学习",()=>{Finish();if(Selected.Count==0)return;Negative=false;DialogResult=DialogResult.OK;Close();});
   }else Add("继续打印",()=>{Finish();if(Selected.Count==0){MessageBox.Show(this,"至少勾选一张图纸。");return;}if(Selected.Any(f=>Selected.Any(g=>!ReferenceEquals(f,g)&&FrameEngine.Overlap(new FrameRules.Bounds(f.MinX,f.MinY,f.MaxX-f.MinX,f.MaxY-f.MinY),new FrameRules.Bounds(g.MinX,g.MinY,g.MaxX-g.MinX,g.MaxY-g.MinY))>.8))){
    if(MessageBox.Show(this,"勾选图框存在较大重叠，可能重复打印。仍然继续？","重叠图框确认",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
   }
   DialogResult=DialogResult.OK;Close();});
   var cancel=Add("取消",()=>{DialogResult=DialogResult.Cancel;Close();});CancelButton=cancel;
   Controls.Add(grid);Controls.Add(bottom);Controls.Add(top);RefreshRows();
  }
  void NotifyMarks(){
   MarksChanged?.Invoke(visible.ToList(),new HashSet<FrameInfo>(selected));
  }
  void RefreshRows(){
   grid.EndEdit();refreshing=true;
   try{
    grid.Rows.Clear();visible.Clear();
    // Recommended / normal candidates first; low-score candidates appended only when requested.
    // The same visible list is the sole source for display and plot-confirmation order.
    bool Normal(FrameInfo f)=>f.Evidence==null||f.Evidence.Recommended||f.Evidence.Score>=45;
    visible.AddRange(frames.Where(Normal));
    visible.AddRange(frames.Where(f=>!Normal(f)&&(showAll.Checked||selected.Contains(f))));
    for(int i=0;i<visible.Count;i++){
     var f=visible[i];var e=f.Evidence;
     int j=grid.Rows.Add(selected.Contains(f),i+1,e==null?"手动":e.Kind+(e.Label==e.Kind?"":" / "+e.Label),string.Format("{0:0.##} × {1:0.##}",f.MaxX-f.MinX,f.MaxY-f.MinY),e==null?"指定":e.Score.ToString(),e?.Reason??"用户指定窗口");
     grid.Rows[j].Tag=f;
     if(e!=null&&!e.Recommended)grid.Rows[j].DefaultCellStyle.ForeColor=Color.DarkGoldenrod;
    }
   }finally{refreshing=false;}
   NotifyMarks();
  }
 }
 internal sealed class LibraryForm:Form {
  FrameLibrary lib;readonly ListBox list;
  public LibraryForm(FrameLibrary lib){
   this.lib=lib;Text="Evan 图框学习库";StartPosition=FormStartPosition.CenterParent;ClientSize=new Size(555,345);Font=new Font("Microsoft YaHei UI",9);
   list=new ListBox{Dock=DockStyle.Fill};var bottom=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=42};
   void ActionButton(string title,Action action){var b=new Button{Text=title,AutoSize=true};b.Click+=delegate{try{action();}catch(Exception e){MessageBox.Show(this,e.Message);}};bottom.Controls.Add(b);}
   ActionButton("导入合并",()=>{using(var d=new OpenFileDialog{Filter="Evan 图框库 (*.json)|*.json"})if(d.ShowDialog(this)==DialogResult.OK){if(!System.IO.File.Exists(d.FileName))return;int n=lib.Merge(FrameLibrary.Read(d.FileName));lib.Save(FrameLibrary.DefaultPath);Reload();MessageBox.Show(this,"新增 "+n+" 条");}});
   ActionButton("导出",()=>{using(var d=new SaveFileDialog{Filter="Evan 图框库 (*.json)|*.json",FileName="Evan-frame-library.json"})if(d.ShowDialog(this)==DialogResult.OK)lib.Save(d.FileName);});
   ActionButton("删除所选",()=>{if(list.SelectedIndex>=0&&MessageBox.Show(this,"删除该学习记录？","确认",MessageBoxButtons.YesNo)==DialogResult.Yes){lib.Patterns.RemoveAt(list.SelectedIndex);lib.Save(FrameLibrary.DefaultPath);Reload();}});
   ActionButton("关闭",()=>Close());Controls.Add(list);Controls.Add(bottom);Reload();
  }
  void Reload(){list.Items.Clear();foreach(var p in lib.Patterns)list.Items.Add((p.Negative?"[排除] ":"[图框] ")+(p.Label??"图框")+" | "+p.Fingerprint.Substring(0,Math.Min(20,p.Fingerprint.Length)));}
 }
}










