using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Aeris;
internal static class StorageTests {
    internal static void Run(Action<string,Action> test,Action<bool,string> assert){
        test("State readers permit atomic replacement and retain a coherent snapshot",()=>{
            using var files=new Fixture();Storage.Write(files.Path,new{Generation=1});
            using(var stream=Storage.OpenRead(files.Path)){
                Storage.Write(files.Path,new{Generation=2});
                using var reader=new StreamReader(stream);var old=JsonSerializer.Deserialize<JsonElement>(reader.ReadToEnd());
                assert(old.GetProperty("Generation").GetInt32()==1,"An open reader lost its original snapshot.");
                assert(Storage.Read<JsonElement>(files.Path).GetProperty("Generation").GetInt32()==2,"The replacement was not published.");
            }
        });
        test("Transient Windows reader locks are retried without losing state",()=>{
            using var files=new Fixture();Storage.Write(files.Path,new{Generation=1});
            var legacy=File.Open(files.Path,FileMode.Open,FileAccess.Read,FileShare.Read);
            var writer=Task.Run(()=>Storage.Write(files.Path,new{Generation=2}));
            try{Thread.Sleep(100);}finally{legacy.Dispose();}
            writer.GetAwaiter().GetResult();assert(Storage.Read<JsonElement>(files.Path).GetProperty("Generation").GetInt32()==2,"Transient sharing was not recovered.");
        });
        test("Persistent file locks fail within a bound and preserve the previous journal",()=>{
            using var files=new Fixture();Storage.Write(files.Path,new{Generation=1});bool failed=false;
            using(var legacy=File.Open(files.Path,FileMode.Open,FileAccess.Read,FileShare.Read)){
                var clock=System.Diagnostics.Stopwatch.StartNew();try{Storage.Write(files.Path,new{Generation=2});}catch(IOException error){failed=error.InnerException is UnauthorizedAccessException or IOException;}
                assert(failed && clock.Elapsed<TimeSpan.FromSeconds(3),"Persistent access failure was swallowed or retried indefinitely.");
            }
            assert(Storage.Read<JsonElement>(files.Path).GetProperty("Generation").GetInt32()==1,"A failed update corrupted the last state.");
            assert(Directory.GetFiles(files.Directory,"*.tmp").Length==0,"Temporary files leaked after a failed update.");
        });
        test("Concurrent journal readers and writers never expose partial JSON",()=>{
            using var files=new Fixture();Storage.Write(files.Path,new{Generation=0,Payload=new string('x',2048)});
            var writers=Enumerable.Range(0,4).Select(worker=>Task.Run(()=>{for(int i=0;i<100;i++){try{Storage.Write(files.Path,new{Generation=worker*100+i,Payload=new string('x',2048)});}catch(Exception error){throw new Exception(error.ToString()+" HRESULT="+error.InnerException?.HResult,error);}}})).ToArray();
            var readers=Enumerable.Range(0,4).Select(_=>Task.Run(()=>{for(int i=0;i<400;i++){JsonElement value;try{value=Storage.Read<JsonElement>(files.Path);}catch(Exception error){throw new Exception(error.ToString()+" HRESULT="+error.HResult,error);}assert(value.GetProperty("Payload").GetString()!.Length==2048,"A reader observed partial JSON.");}})).ToArray();
            Task.WhenAll(writers.Concat(readers)).GetAwaiter().GetResult();
            assert(Directory.GetFiles(files.Directory,"*.tmp").Length==0,"Concurrent updates leaked temporary files.");
        });
    }
    private sealed class Fixture : IDisposable {
        internal string Directory {get;}=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"Aeris.Storage."+Guid.NewGuid().ToString("N"));
        internal string Path=>System.IO.Path.Combine(Directory,"journal.json");
        public void Dispose(){if(!System.IO.Directory.Exists(Directory))return;foreach(var file in System.IO.Directory.GetFiles(Directory))File.Delete(file);System.IO.Directory.Delete(Directory);}
    }
}
