using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using System.Xml;

namespace PennywiseCaptions {
 public sealed class ExportFailure : Exception { public readonly string Code; public ExportFailure(string code):base(code){Code=code;} }
 public sealed class RunResult { public int ExitCode; public string Output; public string Error; }
 public sealed class ChildRunner : IDisposable {
  readonly object gate=new object(); Process running; IntPtr job=IntPtr.Zero; bool cancelled;
  [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr a,string name);
  [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr j,int c,IntPtr p,uint n);
  [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr j,IntPtr p);
  [DllImport("kernel32.dll")] static extern bool TerminateJobObject(IntPtr j,uint code);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
  [StructLayout(LayoutKind.Sequential)] struct Basic { public long PerProcess,PerJob; public uint Flags; public UIntPtr Min,Max; public uint Active; public UIntPtr Affinity; public uint Priority,Scheduling; }
  [StructLayout(LayoutKind.Sequential)] struct Io {public ulong A,B,C,D,E,F;}
  [StructLayout(LayoutKind.Sequential)] struct Limits { public Basic Basic; public Io Io; public UIntPtr A,B,C,D; }
  public static string Quote(string s) {
   var b=new StringBuilder("\"");int slashes=0;
   foreach(char c in s){if(c=='\\'){slashes++;continue;}if(c=='\"'){b.Append('\\',slashes*2+1);b.Append(c);}else{b.Append('\\',slashes);b.Append(c);}slashes=0;}
   b.Append('\\',slashes*2);b.Append('"');return b.ToString();
  }
  public RunResult Run(string exe,IEnumerable<string> args,string cwd,bool visible,int milliseconds) {
   lock(gate){if(running!=null)throw new ExportFailure("BUSY"); if(cancelled)throw new ExportFailure("CANCELLED");running=new Process();}
   var output=new StringBuilder();var error=new StringBuilder();bool overflow=false;
   try {
    job=CreateJobObject(IntPtr.Zero,null);if(job==IntPtr.Zero)throw new ExportFailure("PROCESS_GUARD");
    var lim=new Limits();lim.Basic.Flags=0x2000;int bytes=Marshal.SizeOf(lim);IntPtr mem=Marshal.AllocHGlobal(bytes);
    try{Marshal.StructureToPtr(lim,mem,false);if(!SetInformationJobObject(job,9,mem,(uint)bytes))throw new ExportFailure("PROCESS_GUARD");}finally{Marshal.FreeHGlobal(mem);}
    var psi=new ProcessStartInfo(exe,String.Join(" ",args.Select(Quote))){UseShellExecute=false,WorkingDirectory=cwd,CreateNoWindow=!visible,RedirectStandardOutput=!visible,RedirectStandardError=!visible,RedirectStandardInput=!visible};
    psi.EnvironmentVariables["PYTHONUTF8"]="1";psi.EnvironmentVariables["PYTHONIOENCODING"]="utf-8";
    if(!visible){psi.StandardOutputEncoding=Encoding.UTF8;psi.StandardErrorEncoding=Encoding.UTF8;}
    running.StartInfo=psi;
    if(!visible){
     running.OutputDataReceived+=(s,e)=>{if(e.Data!=null)lock(output){if(output.Length+e.Data.Length>8*1024*1024){overflow=true;TerminateJobObject(job,1);}else output.AppendLine(e.Data);}};
     running.ErrorDataReceived+=(s,e)=>{if(e.Data!=null)lock(error){if(error.Length+e.Data.Length>8*1024*1024){overflow=true;TerminateJobObject(job,1);}else error.AppendLine(e.Data);}};
    }
    running.Start();if(!AssignProcessToJobObject(job,running.Handle)){running.Kill();throw new ExportFailure("PROCESS_GUARD");}
    lock(gate){if(cancelled){TerminateJobObject(job,130);throw new ExportFailure("CANCELLED");}}
    if(!visible){running.StandardInput.Close();running.BeginOutputReadLine();running.BeginErrorReadLine();}
    if(!running.WaitForExit(milliseconds)){TerminateJobObject(job,124);running.WaitForExit(5000);throw new ExportFailure("TIMEOUT");}
    running.WaitForExit();if(cancelled)throw new ExportFailure("CANCELLED");if(overflow)throw new ExportFailure("OUTPUT_LIMIT");
    return new RunResult{ExitCode=running.ExitCode,Output=output.ToString(),Error=error.ToString()};
   } finally {lock(gate){if(job!=IntPtr.Zero){CloseHandle(job);job=IntPtr.Zero;} if(running!=null){running.Dispose();running=null;}}}
  }
  public void Cancel(){lock(gate){cancelled=true;if(job!=IntPtr.Zero)TerminateJobObject(job,130);}}
  public void Dispose(){Cancel();}
 }
 public sealed class CaptionRecord {
  public string album {get;set;} public string mediaReference {get;set;} public string title {get;set;} public string caption {get;set;} public string captureMetadata {get;set;} public string sourceSha256 {get;set;}
 }
 public static class ExportCore {
  public const string EngineName="icloudpd-1.35.0-windows-amd64.exe";
  public const string EngineHash="52a277aa29f64aaa7116fcc1af50a45153d0476109d65d77c31d2861845c9eea";
  public static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
  public static string Sha(string path){using(var s=File.OpenRead(path))using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(s)).Replace("-","").ToLowerInvariant();}
  public static void CheckEngine(string path){if(!File.Exists(path)||Sha(path)!=EngineHash)throw new ExportFailure("ENGINE_INTEGRITY");}
  public static void Text(string s,int max,bool multiline){if(s==null||s.Length>max||s.Any(c=>(Char.IsControl(c)&&!(multiline&&(c=='\r'||c=='\n'||c=='\t')))||c=='\u007f'))throw new ExportFailure("TEXT_FORMAT");}
  public static string[] Albums(string output){
   string[] lines=output.Replace("\r\n","\n").TrimEnd('\n').Split('\n');
   if(lines.Length<2||lines[0]!="Albums:")throw new ExportFailure("ALBUM_FORMAT");
   var seen=new HashSet<string>(StringComparer.Ordinal);var albums=new List<string>();
   foreach(string line in lines.Skip(1)){Text(line,1000,false);if(String.IsNullOrWhiteSpace(line)||!seen.Add(line))throw new ExportFailure("ALBUM_FORMAT");albums.Add(line);}
   return albums.ToArray();
  }
  public static List<string> Arguments(string email,string cookies) {
   Text(email,254,false);if(!Regex.IsMatch(email,"^[^\\s@\"\\\\]+@[^\\s@\"\\\\]+\\.[^\\s@\"\\\\]+$"))throw new ExportFailure("EMAIL_FORMAT");
   return new List<string>{"--username",email,"--cookie-directory",cookies,"--password-provider","console","--mfa-provider","console","--no-progress-bar","--log-level","info","--adp-web-access"};
  }
  public static List<string> AlbumArguments(string email,string cookies,string album,string directory,bool inventory){
   Text(album,1000,false);if(String.IsNullOrWhiteSpace(album))throw new ExportFailure("NO_ALBUM");
   var a=Arguments(email,cookies);a.AddRange(new[]{"--album",album,"--directory",directory,"--size","original","--skip-live-photos","--keep-unicode-in-filenames","--file-match-policy","name-id7","--folder-structure","{:%Y/%m/%d}",inventory?"--only-print-filenames":"--xmp-sidecar-only"});return a;
  }
  static string Under(string root,string path){string parent=Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;string full=Path.GetFullPath(path);if(!full.StartsWith(parent,StringComparison.OrdinalIgnoreCase))throw new ExportFailure("PATH_SCOPE");return full;}
  public static string[] Inventory(string root,string output){
   var result=new List<string>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   foreach(string line in output.Replace("\r\n","\n").Split('\n')){if(line.Length==0)continue;Text(line,2000,false);if(!Path.IsPathRooted(line))throw new ExportFailure("INVENTORY_FORMAT");string full=Under(root,line);if(!seen.Add(full))throw new ExportFailure("DUPLICATE_PATH");result.Add(full);}
   if(result.Count==0||result.Count>100000)throw new ExportFailure("EMPTY_OR_LARGE_ALBUM");return result.ToArray();
  }
  public static List<CaptionRecord> ReadAlbum(string root,string album,string[] inventory){
   var expected=new HashSet<string>(inventory.Select(p=>Under(root,p)+".xmp"),StringComparer.OrdinalIgnoreCase);
   if(expected.Count!=inventory.Length)throw new ExportFailure("DUPLICATE_PATH");
   string[] actual=Directory.GetFiles(root,"*",SearchOption.AllDirectories);
   if(actual.Any(p=>(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)||!expected.SetEquals(actual))throw new ExportFailure("INCOMPLETE_EXPORT");
   var rows=new List<CaptionRecord>();
   foreach(string p in inventory){
    string file=p+".xmp";if(new FileInfo(file).Length>2*1024*1024)throw new ExportFailure("XMP_LIMIT");
    var settings=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=2*1024*1024};var doc=new XmlDocument{XmlResolver=null};
    try{using(var reader=XmlReader.Create(file,settings))doc.Load(reader);}catch(XmlException){throw new ExportFailure("XMP_FORMAT");}
    if(doc.DocumentElement==null||doc.DocumentElement.NamespaceURI!="adobe:ns:meta/"||!doc.DocumentElement.GetAttribute("xmptk","adobe:ns:meta/").StartsWith("icloudpd 1.35.0"))throw new ExportFailure("XMP_SOURCE");
    Func<string,string,string> field=(name,ns)=>{var nodes=doc.GetElementsByTagName(name,ns);if(nodes.Count>1)throw new ExportFailure("XMP_DUPLICATE_FIELD");string value=nodes.Count==0?"":nodes[0].InnerText;Text(value,1000000,true);return value;};
    rows.Add(new CaptionRecord{album=album,mediaReference=Path.GetFileName(p),title=field("title","http://purl.org/dc/elements/1.1/"),caption=field("description","http://purl.org/dc/elements/1.1/"),captureMetadata=field("CreateDate","http://ns.adobe.com/xap/1.0/"),sourceSha256=Sha(file)});
   }return rows;
  }
  static string Csv(string s){if(s.Length>0&&"=+-@".IndexOf(s.TrimStart().FirstOrDefault())>=0)s="'"+s;return "\""+s.Replace("\"","\"\"")+"\"";}
  public static string Bundle(string destination,List<CaptionRecord> rows,int albumCount){
   if(rows.Count==0||!rows.Any(r=>r.title.Length>0||r.caption.Length>0))throw new ExportFailure("NO_CAPTIONS");
   var json=new JavaScriptSerializer{MaxJsonLength=64*1024*1024};string records=json.Serialize(rows);
   var receipt=new {format="pennywise-captions-v1",exportedUtc=DateTime.UtcNow.ToString("o"),engine="icloudpd 1.35.0",albums=albumCount,records=rows.Count,withText=rows.Count(r=>r.title.Length>0||r.caption.Length>0),withoutText=rows.Count(r=>r.title.Length==0&&r.caption.Length==0),note="Selected-album metadata only. Blank title/caption fields are recorded explicitly. Capture metadata is not a defect-discovery date. Media references include icloudpd asset-ID suffixes. No captions are deduplicated by text or basename. Original XMP is retained locally; sourceSha256 identifies it. No account credentials or GPS fields are included."};
   var csv=new StringBuilder("Album,Media reference,Title,Caption,Capture metadata,Source SHA256\r\n");
   foreach(var r in rows)csv.AppendLine(String.Join(",",new[]{r.album,r.mediaReference,r.title,r.caption,r.captureMetadata,r.sourceSha256}.Select(Csv)));
   string tmp=destination+".partial";if(File.Exists(destination)||File.Exists(tmp))throw new ExportFailure("OUTPUT_EXISTS");
   try{using(var fs=new FileStream(tmp,FileMode.CreateNew))using(var zip=new ZipArchive(fs,ZipArchiveMode.Create)){
    var files=new Dictionary<string,string>{{"captions.json",records},{"captions.csv",csv.ToString()},{"receipt.json",json.Serialize(receipt)},{"READ-ME.txt","Send this ZIP to steve@pennywiseit.com.au. The JSON preserves the original title/caption wording. CSV is a viewing copy with formula-leading text escaped. This export is not approval of any complaint report.\r\n"}};
    foreach(var pair in files){var entry=zip.CreateEntry(pair.Key,CompressionLevel.Optimal);using(var writer=new StreamWriter(entry.Open(),Utf8))writer.Write(pair.Value);}
   }if(new FileInfo(tmp).Length>20*1024*1024)throw new ExportFailure("EMAIL_SIZE");File.Move(tmp,destination);return destination;
   }finally{if(File.Exists(tmp))File.Delete(tmp);}
  }
 }
 public sealed class ExportWindow:Form {
  readonly ChildRunner runner=new ChildRunner();readonly string engine;readonly string session;readonly string cookies;string email;string[] albums;bool busy;
  readonly Panel body=new Panel();readonly Label heading=new Label();readonly Label status=new Label();readonly Color navy=Color.FromArgb(23,50,77);readonly Color teal=Color.FromArgb(20,125,133);
  public ExportWindow(){
   Text="Pennywise | Photo captions";ClientSize=new Size(650,650);MinimumSize=new Size(620,640);Font=new Font("Segoe UI",10);BackColor=Color.White;AutoScaleMode=AutoScaleMode.Dpi;
   heading.Text="Send your photo captions";heading.Font=new Font("Segoe UI",21,FontStyle.Bold);heading.ForeColor=navy;heading.SetBounds(28,23,590,40);Controls.Add(heading);
   status.ForeColor=teal;status.SetBounds(30,575,580,54);status.Anchor=AnchorStyles.Left|AnchorStyles.Right|AnchorStyles.Bottom;Controls.Add(status);
   body.SetBounds(30,85,590,470);body.Anchor=AnchorStyles.Top|AnchorStyles.Left|AnchorStyles.Right|AnchorStyles.Bottom;Controls.Add(body);
   engine=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,ExportCore.EngineName);
   session=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"PennywiseCaptionExport",Guid.NewGuid().ToString("N"));cookies=Path.Combine(session,"signin");
   FormClosing+=(s,e)=>runner.Cancel();ShowStart();
  }
  Label LabelAt(string text,int y,int h){var x=new Label{Text=text,ForeColor=navy,AutoSize=false};x.SetBounds(0,y,575,h);body.Controls.Add(x);return x;}
  Button ButtonAt(string text,int y,EventHandler click){var b=new Button{Text=text,BackColor=teal,ForeColor=Color.White,FlatStyle=FlatStyle.Flat};b.SetBounds(0,y,270,43);b.Click+=click;body.Controls.Add(b);return b;}
  void ShowStart(){body.Controls.Clear();LabelAt("Choose the iCloud albums for your report. This utility reads titles and captions; it does not change or delete your photos.",0,65);LabelAt("Your Apple sign-in stays on this computer. Nothing is sent automatically. The return ZIP contains only the selected album captions and photo references.",78,75);LabelAt("Apple Account email",170,28);var input=new TextBox();input.SetBounds(0,202,540,32);body.Controls.Add(input);
   var consent=new CheckBox{Text="I agree to use icloudpd to read my selected iCloud albums.",AutoSize=false};consent.SetBounds(0,250,560,45);body.Controls.Add(consent);
   LabelAt("A separate sign-in window will ask for your Apple password and verification code. Typing the password may show no characters. Approve Apple's notification on your phone if asked.",305,80);
   ButtonAt("1. Sign in and load albums",410,async(s,e)=>{if(!consent.Checked){status.Text="Please tick the permission box first.";return;}email=input.Text.Trim();await Work(async()=>{ExportCore.CheckEngine(engine);Directory.CreateDirectory(cookies);var a=ExportCore.Arguments(email,cookies);a.Add("--auth-only");var result=await Task.Run(()=>runner.Run(engine,a,session,true,600000));if(result.ExitCode!=0)throw new ExportFailure("SIGNIN");a=ExportCore.Arguments(email,cookies);a[a.IndexOf("--log-level")+1]="error";a.Add("--list-albums");result=await Task.Run(()=>runner.Run(engine,a,session,false,600000));if(result.ExitCode!=0)throw new ExportFailure("ALBUM_READ");albums=ExportCore.Albums(result.Output);ShowAlbums();},"Signing in, then reading album names. Keep the sign-in window open.");});
  }
  void ShowAlbums(){body.Controls.Clear();LabelAt("Tick only the albums for your report. Leave personal albums unticked. Nothing is selected automatically.",0,52);var list=new CheckedListBox{CheckOnClick=true,HorizontalScrollbar=true};list.SetBounds(0,65,575,325);list.Items.AddRange(albums.Cast<object>().ToArray());body.Controls.Add(list);
   ButtonAt("2. Export selected captions",410,async(s,e)=>{string[] selected=list.CheckedItems.Cast<string>().ToArray();if(selected.Length==0){status.Text="Please tick at least one report album.";return;}await Work(async()=>{
    var rows=new List<CaptionRecord>();int n=0;
    foreach(string album in selected){n++;status.Text="Reading album "+n+" of "+selected.Length+". Please keep this window open.";string dir=Path.Combine(session,"source","A"+n.ToString("D3"));Directory.CreateDirectory(dir);
     var inventory=await Task.Run(()=>runner.Run(engine,ExportCore.AlbumArguments(email,cookies,album,dir,true),session,false,600000));if(inventory.ExitCode!=0)throw new ExportFailure("INVENTORY_READ");string[] paths=ExportCore.Inventory(dir,inventory.Output);
     var result=await Task.Run(()=>runner.Run(engine,ExportCore.AlbumArguments(email,cookies,album,dir,false),session,false,600000));if(result.ExitCode!=0||!result.Output.Contains("All photos and videos have been downloaded"))throw new ExportFailure("CAPTION_READ");
     rows.AddRange(await Task.Run(()=>ExportCore.ReadAlbum(dir,album,paths)));
    }
    string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"Pennywise Caption Exports",DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N").Substring(0,6));Directory.CreateDirectory(folder);string zip=await Task.Run(()=>ExportCore.Bundle(Path.Combine(folder,"Captions-for-Steve.zip"),rows,selected.Length));ShowDone(rows,zip);
   },"Starting the selected-album export.");});status.Text="Choose your report albums.";
  }
  void ShowDone(List<CaptionRecord> rows,string zip){body.Controls.Clear();int withText=rows.Count(r=>r.title.Length>0||r.caption.Length>0);LabelAt("Your ZIP is ready: "+withText+" records contain titles or captions. "+(rows.Count-withText)+" records have no text. These counts cover the selected albums only.",0,68);LabelAt("Check the preview below includes wording you recognise. Then attach Captions-for-Steve.zip to an email to Steve. Do not send the sign-in or source folders.",80,70);
   var preview=new TextBox{Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,WordWrap=true};preview.SetBounds(0,160,575,228);preview.Text=String.Join("\r\n\r\n",rows.Where(r=>r.title.Length>0||r.caption.Length>0).Take(5).Select(r=>r.album+"\r\n"+r.mediaReference+"\r\n"+r.title+"\r\n"+r.caption));body.Controls.Add(preview);
   ButtonAt("3. Open folder to email the ZIP",410,(s,e)=>Process.Start(new ProcessStartInfo("explorer.exe","/select,"+ChildRunner.Quote(zip)){UseShellExecute=true}));status.Text="Attach only Captions-for-Steve.zip to your email. Nothing has been sent yet.";
  }
  async Task Work(Func<Task> action,string progress){if(busy)return;busy=true;body.Enabled=false;status.Text=progress;try{await action();}catch(ExportFailure ex){if(!IsDisposed)status.Text="Export stopped ("+ex.Code+"). Nothing has been sent. Tell Steve this code.";}catch(Exception){if(!IsDisposed)status.Text="Export stopped (UNEXPECTED). Nothing has been sent. Tell Steve this code.";}finally{busy=false;if(!IsDisposed)body.Enabled=true;}}
  protected override void Dispose(bool disposing){if(disposing)runner.Dispose();base.Dispose(disposing);}
 }
 public static class Program {
  [STAThread] public static void Main(){Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);Application.Run(new ExportWindow());}
 }
}
