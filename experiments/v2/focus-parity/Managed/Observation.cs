using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Wpf;

internal static class Observation
{
    internal record Row(int Id,string Name,string Kind,int Parent,long PrivateBytes,long WorkingSetBytes,double CpuMs,
        int Handles,int Threads,DateTime StartedUtc);
    internal record Sample(string Stage,long PrivateBytes,long WorkingSetBytes,IReadOnlyList<Row> Processes,
        bool ExactWebViewGroup,string? WebViewVersion);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Entry {
        public uint Size,Usage,Pid;
        public nint Heap;
        public uint Module,Threads,Parent;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)]public string File;
    }
    [DllImport("kernel32.dll",SetLastError=true)]static extern nint CreateToolhelp32Snapshot(uint flag,uint pid);
    [DllImport("kernel32.dll",EntryPoint="Process32FirstW",SetLastError=true)]static extern bool ProcessFirst(nint snap,ref Entry e);
    [DllImport("kernel32.dll",EntryPoint="Process32NextW",SetLastError=true)]static extern bool ProcessNext(nint snap,ref Entry e);
    [DllImport("kernel32.dll")]static extern bool CloseHandle(nint h);

    internal static Sample Tree(string stage,WebView2? web,string output,IReadOnlyList<Row>? known=null)
    {
        var topology=new Dictionary<int,int>();
        nint h=CreateToolhelp32Snapshot(2,0);
        if(h==-1||h==0)throw new System.ComponentModel.Win32Exception();
        try {
            var entry=new Entry{Size=(uint)Marshal.SizeOf<Entry>(),File=""};
            if(!ProcessFirst(h,ref entry))throw new System.ComponentModel.Win32Exception();
            do {topology[(int)entry.Pid]=(int)entry.Parent;}while(ProcessNext(h,ref entry));
        }finally{CloseHandle(h);}
        int root=Environment.ProcessId;
        var ids=new HashSet<int>{root};
        bool change;
        do{change=false;foreach(var (id,parent) in topology)if(ids.Contains(parent))change|=ids.Add(id);}while(change);
        var group=new Dictionary<int,string>();
        if(web?.CoreWebView2 is {} core)
        {
            foreach(var p in core.Environment.GetProcessInfos()) group[(int)p.ProcessId]=p.Kind.ToString();
            Program.Require(group.ContainsKey((int)core.BrowserProcessId) && group.Values.Any(v=>v=="Renderer"),
                "exact sandboxed WebView2 process list omitted the browser or renderer");
            ids.UnionWith(group.Keys);
        }
        var revisit=known?.ToDictionary(p=>p.Id)??[];
        ids.UnionWith(revisit.Keys);
        var rows=new List<Row>();
        foreach(int id in ids.Order())
        {
            try {
                using var p=Process.GetProcessById(id);
                if(revisit.TryGetValue(id,out var previous) && previous.StartedUtc!=p.StartTime.ToUniversalTime())continue;
                p.Refresh();
                rows.Add(new Row(id,p.ProcessName,group.GetValueOrDefault(id,revisit.GetValueOrDefault(id)?.Kind??
                    (id==root?"host":"descendant")),topology.GetValueOrDefault(id),p.PrivateMemorySize64,p.WorkingSet64,
                    p.TotalProcessorTime.TotalMilliseconds,p.HandleCount,p.Threads.Count,p.StartTime.ToUniversalTime()));
            }catch(Exception e) when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){
                if(group.ContainsKey(id)||id==root) throw;
            }
        }
        var sample=new Sample(stage,rows.Sum(x=>x.PrivateBytes),rows.Sum(x=>x.WorkingSetBytes),rows,group.Count>0,web?.CoreWebView2?.Environment.BrowserVersionString);
        var json=JsonSerializer.Serialize(sample,new JsonSerializerOptions(JsonSerializerDefaults.Web));
        File.AppendAllText(Path.Combine(output,"original-resources.ndjson"),json+Environment.NewLine);
        Console.WriteLine("V2_PARTICIPANTS "+json);
        return sample;
    }
}
