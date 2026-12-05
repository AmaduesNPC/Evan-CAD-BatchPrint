using System;
using System.Collections.Generic;
using System.IO;
#if !NETFRAMEWORK
using System.Text.Json;
#endif
using System.Drawing;
using System.Windows.Forms;
namespace Evan {
public class BpPreferences {
 public string Paper {get;set;}="A4";
 public string Orientation {get;set;}="自动";
 public bool Mono {get;set;}=true;
 public string PdfStyle {get;set;}
 public bool Merge {get;set;}=true;
 public bool Lineweights {get;set;}=true;
 public bool OpenResult {get;set;}=false;
 public bool RecognizeBlocks {get;set;}=true;
 public bool RecognizeRectangles {get;set;}=true;
 public bool RecognizeLines {get;set;}=true;
 public int Scale {get;set;}=100;
 public static string PrefPath {get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Evan","print-settings.json");}}
 public static BpPreferences Current {get;private set;}=Load(PrefPath);
 public static BpPreferences Load(string path){
  try{var p=JsonSerializer.Deserialize<BpPreferences>(File.ReadAllText(path));if(p!=null){p.Normalize();return p;}}catch{}
  return new BpPreferences();
 }
 public void Normalize(){if(Array.IndexOf(new[]{"A4","A3","A2","A1","A0","按比例选纸"},Paper)<0)Paper="A4";if(Array.IndexOf(new[]{"自动","横向","纵向"},Orientation)<0)Orientation="自动";Scale=Compat.Clamp(Scale,1,100000);}
 public void Save(string path){Normalize();Directory.CreateDirectory(Path.GetDirectoryName(path));string tmp=path+".new";File.WriteAllText(tmp,JsonSerializer.Serialize(this,new JsonSerializerOptions{WriteIndented=true}));Compat.ReplaceFile(tmp,path);}
 public void Apply(){Save(PrefPath);Current=this;}
}
public class BpQuickForm:Form {
 ComboBox paper,orientation,style;CheckBox mono,merge,lineweights,open,blocks,rects,lines,remember;TextBox dir;NumericUpDown scale;
 public BpPreferences Settings;public string OutDir;public List<int> SelectedFrames;
 readonly bool settingsOnly;
 public BpQuickForm(int count,string outDir,bool settingsOnly=false,List<double[]> frameSizes=null,List<string> styles=null){
  this.settingsOnly=settingsOnly;var p=BpPreferences.Current;OutDir=outDir;
  Text=settingsOnly?"Evan-打印设置 | v2.1.4":"Evan-批打到文件 | "+count+" 张图纸";
  ClientSize=new Size(600,355);FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=false;MinimizeBox=false;StartPosition=FormStartPosition.CenterScreen;AutoScaleMode=AutoScaleMode.Dpi;Font=new Font("Microsoft YaHei UI",9);
  var opts=new GroupBox{Text="打印设置",Location=new Point(12,8),Size=new Size(576,116)};
  opts.Controls.Add(new Label{Text="纸张",Location=new Point(12,27),AutoSize=true});
  paper=new ComboBox{Location=new Point(58,23),Width=135,DropDownStyle=ComboBoxStyle.DropDownList};
  paper.Items.AddRange(new object[]{"A4","A3","A2","A1","A0","按比例选纸"});paper.SelectedItem=p.Paper;
  opts.Controls.Add(paper);opts.Controls.Add(new Label{Text="方向",Location=new Point(210,27),AutoSize=true});
  orientation=new ComboBox{Location=new Point(252,23),Width=100,DropDownStyle=ComboBoxStyle.DropDownList};orientation.Items.AddRange(new object[]{"自动","横向","纵向"});orientation.SelectedItem=p.Orientation;opts.Controls.Add(orientation);
  opts.Controls.Add(new Label{Text="比例 1:",Location=new Point(365,27),AutoSize=true});
  scale=new NumericUpDown{Location=new Point(420,23),Width=105,Minimum=1,Maximum=100000,Value=p.Scale};opts.Controls.Add(scale);
  mono=Check("黑白打印",12,65,p.Mono);lineweights=Check("打印线宽",142,65,p.Lineweights);opts.Controls.Add(mono);opts.Controls.Add(lineweights);
  if(styles!=null){
   mono.Visible=false;lineweights.Left=400;
   opts.Controls.Add(new Label{Text="打印样式",Location=new Point(12,65),AutoSize=true});
   style=new ComboBox{Location=new Point(80,61),Width=300,DropDownStyle=ComboBoxStyle.DropDownList};
   foreach(var n in styles)style.Items.Add(n);
   string chosen=PrintStyleRules.Initial(styles,p.PdfStyle,p.Mono);
   if(!style.Items.Contains(chosen))style.Items.Add(chosen);
   style.SelectedItem=chosen;opts.Controls.Add(style);
  }
  opts.Controls.Add(new Label{Text="指定纸张时自动布满、居中；按比例选纸时保持比例。",Location=new Point(12,90),AutoSize=true,ForeColor=Color.DimGray});
  Action sync=()=>{bool exact=paper.SelectedIndex==5;scale.Enabled=exact;orientation.Enabled=!exact;};paper.SelectedIndexChanged+=delegate{sync();};sync();
  var output=new GroupBox{Text="输出设置",Location=new Point(12,132),Size=new Size(576,105)};
  merge=Check("合成一个 PDF",12,23,p.Merge);open=Check("完成后打开文件 / 文件夹",185,23,p.OpenResult);output.Controls.Add(merge);output.Controls.Add(open);
  dir=new TextBox{Location=new Point(12,58),Width=475,Text=outDir??"",Enabled=!settingsOnly};var browse=new Button{Text="浏览",Location=new Point(495,56),Width=66,Enabled=!settingsOnly};browse.Click+=delegate{using(var f=new FolderBrowserDialog{SelectedPath=dir.Text})if(f.ShowDialog(this)==DialogResult.OK)dir.Text=f.SelectedPath;};output.Controls.Add(dir);output.Controls.Add(browse);
  var recog=new GroupBox{Text="通用型：图框识别设置（下次框选生效）",Location=new Point(12,244),Size=new Size(576,62)};
  blocks=Check("图块 / 外部参照",12,26,p.RecognizeBlocks);rects=Check("闭合矩形多段线",180,26,p.RecognizeRectangles);lines=Check("散线矩形（含拼接边）",365,26,p.RecognizeLines);
  recog.Controls.AddRange(new Control[]{blocks,rects,lines});recog.Enabled=settingsOnly;
  remember=Check("保存为默认设置",14,322,true);remember.Visible=!settingsOnly;
  var ok=new Button{Text=settingsOnly?"保存设置":"开始打印",Location=new Point(474,317),Width=112,Height=29};
  var cancel=new Button{Text="取消",Location=new Point(381,317),Width=82,Height=29,DialogResult=DialogResult.Cancel};
  CheckedListBox review=null;
  if(!settingsOnly&&frameSizes!=null){
   recog.Visible=false;
   var grp=new GroupBox{Text="识别结果（取消勾选可排除图框）",Location=new Point(12,244),Size=new Size(576,162)};
   review=new CheckedListBox{Location=new Point(10,23),Size=new Size(554,105),CheckOnClick=true,IntegralHeight=false};
   for(int i=0;i<frameSizes.Count;i++)review.Items.Add(string.Format("{0:D2}    {1:0.##} × {2:0.##}",i+1,frameSizes[i][0],frameSizes[i][1]),true);
   var all=new Button{Text="全选",Location=new Point(10,131),Size=new Size(78,24)};
   var none=new Button{Text="全不选",Location=new Point(95,131),Size=new Size(78,24)};
   all.Click+=delegate{for(int i=0;i<review.Items.Count;i++)review.SetItemChecked(i,true);};
   none.Click+=delegate{for(int i=0;i<review.Items.Count;i++)review.SetItemChecked(i,false);};
   grp.Controls.AddRange(new Control[]{review,all,none});Controls.Add(grp);
   remember.Top+=104;ok.Top+=104;cancel.Top+=104;ClientSize=new Size(600,459);
  }
  ok.Click+=delegate{
   if(review!=null){
    SelectedFrames=new List<int>();foreach(int n in review.CheckedIndices)SelectedFrames.Add(n);
    if(SelectedFrames.Count==0){MessageBox.Show(this,"至少选择一张图纸");return;}
   }
   if(!blocks.Checked&&!rects.Checked&&!lines.Checked){MessageBox.Show(this,"至少启用一种图框类型");return;}
   if(!settingsOnly&&string.IsNullOrWhiteSpace(dir.Text)){MessageBox.Show(this,"请选择输出目录");return;}
   if(style!=null&&PrintStyleRules.Find(styles,style.Text)==null){MessageBox.Show(this,"打印样式不可用，请重新选择。");return;}
   Settings=new BpPreferences{Paper=paper.Text,Orientation=orientation.Text,Scale=(int)scale.Value,Mono=style!=null?PrintStyleRules.IsMono(style.Text):mono.Checked,PdfStyle=style!=null?style.Text:mono.Checked==p.Mono?p.PdfStyle:null,Merge=merge.Checked,Lineweights=lineweights.Checked,OpenResult=open.Checked,RecognizeBlocks=blocks.Checked,RecognizeRectangles=rects.Checked,RecognizeLines=lines.Checked};
   try{if(settingsOnly||remember.Checked)Settings.Apply();}catch(Exception e){MessageBox.Show(this,"设置保存失败："+e.Message);return;}
   OutDir=dir.Text.Trim();DialogResult=DialogResult.OK;Close();
  };
  Controls.AddRange(new Control[]{opts,output,recog,remember,cancel,ok});AcceptButton=ok;CancelButton=cancel;
 }
 static CheckBox Check(string text,int x,int y,bool value){return new CheckBox{Text=text,Location=new Point(x,y),AutoSize=true,Checked=value};}
}
}

















