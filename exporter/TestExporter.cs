using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using PennywiseCaptions;

public static class Tests {
 static int checks;
 static void Check(bool ok,string name){if(!ok)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
 static void Fails(Action action,string code){try{action();}catch(ExportFailure e){Check(e.Code==code,"reject "+code);return;}throw new Exception("Accepted "+code);}
 static string Content(ZipArchive z,string name){using(var r=new StreamReader(z.GetEntry(name).Open()))return r.ReadToEnd();}
 [STAThread] public static int Main(string[] args){
  if(args.Length>0&&args[0]=="args"){Console.OutputEncoding=ExportCore.Utf8;Console.Write(new JavaScriptSerializer().Serialize(args.Skip(1).ToArray()));return 0;}
  if(args.Length>0&&args[0]=="fail")return 7;
  if(args.Length>0&&args[0]=="wait"){Thread.Sleep(30000);return 0;}
  if(args.Length>0&&args[0]=="tree"){
   var child=Process.Start(new ProcessStartInfo(typeof(Tests).Assembly.Location,"wait"){UseShellExecute=false,CreateNoWindow=true});File.WriteAllText(args[1],child.Id.ToString());Thread.Sleep(30000);return 0;
  }
  try{
   string fixture=Path.GetFullPath(args[0]);string proof=Path.GetFullPath(args[1]);Directory.CreateDirectory(proof);
   string root=Path.Combine(proof,"test album with spaces");Directory.CreateDirectory(root);
   var expected=new JavaScriptSerializer().Deserialize<Dictionary<string,string>>(File.ReadAllText(Path.Combine(fixture,"expected.json")));
   string p1=Path.Combine(root,"IMG_0001-ID00001.HEIC"),p2=Path.Combine(root,"IMG_0002-ID00002.JPG");
   File.Copy(Path.Combine(fixture,"caption.xmp"),p1+".xmp",true);File.Copy(Path.Combine(fixture,"blank.xmp"),p2+".xmp",true);
   var inventory=ExportCore.Inventory(root,p1+"\r\n"+p2+"\r\n");var rows=ExportCore.ReadAlbum(root,"Property / kitchen",inventory);
   Check(rows.Count==2&&rows[0].title==expected["title"]&&rows[0].caption==expected["caption"],"upstream XML Unicode multiline exact text");
   Check(rows[1].title==""&&rows[1].caption==""&&rows[0].captureMetadata==expected["captureMetadata"],"blank and capture metadata preserved");
   Fails(()=>ExportCore.Inventory(root,p1+"\n"+p1.ToUpperInvariant()),"DUPLICATE_PATH");
   Fails(()=>ExportCore.Inventory(root,Path.Combine(Path.GetDirectoryName(root),"outside.jpg")),"PATH_SCOPE");
   Fails(()=>ExportCore.Inventory(root,""),"EMPTY_OR_LARGE_ALBUM");
   File.Delete(p2+".xmp");Fails(()=>ExportCore.ReadAlbum(root,"Property",inventory),"INCOMPLETE_EXPORT");File.Copy(Path.Combine(fixture,"blank.xmp"),p2+".xmp");
   File.WriteAllText(Path.Combine(root,"extra.xmp"),"x");Fails(()=>ExportCore.ReadAlbum(root,"Property",inventory),"INCOMPLETE_EXPORT");File.Delete(Path.Combine(root,"extra.xmp"));
   File.WriteAllText(p2+".xmp","<!DOCTYPE x [<!ENTITY e SYSTEM 'file:///C:/secret'>]><x>&e;</x>");Fails(()=>ExportCore.ReadAlbum(root,"Property",inventory),"XMP_FORMAT");File.Copy(Path.Combine(fixture,"blank.xmp"),p2+".xmp",true);
   var albums=ExportCore.Albums("Albums:\r\nWhatsApp\r\nTime-lapse\r\nRecently Deleted\r\nFavorites\r\n");Check(albums.Length==4,"real upstream album listing format");
   Fails(()=>ExportCore.Albums("Albums:\nKitchen\nKitchen"),"ALBUM_FORMAT");Fails(()=>ExportCore.Albums("Albums:\nBad\tname"),"TEXT_FORMAT");
   Fails(()=>ExportCore.AlbumArguments("test@example.com",root,"",root,false),"NO_ALBUM");
   var flags=ExportCore.AlbumArguments("test@example.com",root,"Property / kitchen",root,false);
   Check(flags.Contains("--xmp-sidecar-only")&&flags.Contains("--skip-live-photos")&&!flags.Any(f=>f.Contains("delete")||f.Contains("prune")||f.Contains("ignore-indexing")),"read-only options");
   string zip=ExportCore.Bundle(Path.Combine(proof,"Captions-for-Steve.zip"),rows,1);
   using(var z=ZipFile.OpenRead(zip)){
    Check(z.Entries.Select(e=>e.FullName).OrderBy(s=>s).SequenceEqual(new[]{"READ-ME.txt","captions.csv","captions.json","receipt.json"}.OrderBy(s=>s)),"return ZIP exact allowlist");
    var roundtrip=new JavaScriptSerializer().Deserialize<List<CaptionRecord>>(Content(z,"captions.json"));Check(roundtrip[0].title==expected["title"]&&roundtrip[0].caption==expected["caption"],"ZIP preserves exact caption wording");
    Check(Content(z,"captions.csv").Contains("\"'=Cornice"),"CSV formula escape");
    string all=String.Join("\n",z.Entries.Select(e=>Content(z,e.FullName)));Check(!all.Contains("12.3456")&&!all.Contains("65.4321")&&!all.Contains(root)&&!all.Contains("test@example.com"),"no GPS account or machine paths");
   }
   Fails(()=>ExportCore.Bundle(Path.Combine(proof,"empty.zip"),new List<CaptionRecord>{rows[1]},1),"NO_CAPTIONS");
   if(args.Length==3&&args[2]=="core-only"){Console.WriteLine("PASS metadata-only preflight="+checks+"; Windows acceptance NOT run");return 0;}
   string engine=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,ExportCore.EngineName);ExportCore.CheckEngine(engine);Check(true,"real engine pinned SHA256");
   using(var run=new ChildRunner()){
    var version=run.Run(engine,new[]{"--version"},proof,false,60000);Check(version.ExitCode==0&&version.Output.Contains("1.35.0"),"real Windows engine runs");
    var help=run.Run(engine,new[]{"--help"},proof,false,60000);Check(help.ExitCode==0&&help.Output.Contains("--xmp-sidecar-only")&&help.Output.Contains("--adp-web-access"),"real engine required options");
    var failed=run.Run(typeof(Tests).Assembly.Location,new[]{"fail"},proof,false,5000);Check(failed.ExitCode==7,"nonzero exit preserved");
    string[] unusual={"a b","quote\"inside","C:\\space here\\","","é中文"};var echoed=run.Run(typeof(Tests).Assembly.Location,new[]{"args"}.Concat(unusual),proof,false,5000);
    Check(new JavaScriptSerializer().Deserialize<string[]>(echoed.Output).SequenceEqual(unusual),"actual Windows argument quoting");
   }
   string pidPath=Path.Combine(proof,"child.pid");using(var run=new ChildRunner()){
    Fails(()=>run.Run(typeof(Tests).Assembly.Location,new[]{"tree",pidPath},proof,false,2500),"TIMEOUT");
   }
   int pid=Int32.Parse(File.ReadAllText(pidPath));bool stopped=false;try{stopped=Process.GetProcessById(pid).HasExited;}catch(ArgumentException){stopped=true;}Check(stopped,"timeout stops owned descendant");
   using(var run=new ChildRunner()){
    var t=Task.Run(()=>{try{run.Run(typeof(Tests).Assembly.Location,new[]{"wait"},proof,false,20000);return "unexpected";}catch(ExportFailure e){return e.Code;}});Thread.Sleep(500);
    Fails(()=>run.Run(typeof(Tests).Assembly.Location,new[]{"fail"},proof,false,1000),"BUSY");run.Cancel();Check(t.Wait(5000)&&t.Result=="CANCELLED","cancel completes without detached worker");
   }
   Application.EnableVisualStyles();using(var form=new ExportWindow()){
    form.Show();Application.DoEvents();Check(form.Text=="Pennywise | Photo captions"&&form.Visible,"packaged GUI visible");
    using(var image=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(image,new Rectangle(0,0,form.Width,form.Height));image.Save(Path.Combine(proof,"windows-start.png"));}
    var body=form.Controls.OfType<Panel>().Single();Check(body.Controls.OfType<CheckBox>().Single().Checked==false,"consent unchecked");
    Check(body.Controls.Cast<Control>().All(c=>c.Right<=body.Width&&c.Bottom<=body.Height),"start controls inside window");
    form.Close();
   }
   Console.WriteLine("PASS total="+checks);File.WriteAllText(Path.Combine(proof,"checks.txt"),"Windows acceptance passed: "+checks+" checks\r\nLive Apple sign-in and the customer's account captions NOT tested.\r\n");return 0;
  }catch(Exception e){Console.Error.WriteLine("FAIL "+e);return 1;}
 }
}
