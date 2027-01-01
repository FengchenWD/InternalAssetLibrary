using System.Net;
using System.Text;
using System.Text.Json;
using InternalAssetLibrary.Client.Core.Http;
using InternalAssetLibrary.Contracts;

internal static class LutRecycleClientSelfTests
{
    public static async Task<int> RunAsync(string output)
    {
        using var handler = new LutHandler();
        using var http = new HttpClient(handler);
        var api = new AssetLibraryApiClient(http, new Uri("https://fixture.invalid/"));
        var recycled = await api.ListAllTeamLutsAsync(new(State: TeamLutState.Recycled));
        Need(recycled.Count == 201 && recycled.Select(x => x.Id).Distinct().Count() == 201 && handler.Reads == 2,
            "recycled-query-loads-both-pages-without-200-row-truncation");
        var id = recycled[0].Id;
        await api.RestoreTeamLutAsync(id);
        Need((await api.ListAllTeamLutsAsync()).Single().Id == id &&
            (await api.ListAllTeamLutsAsync(new(State: TeamLutState.Recycled))).Count == 200,
            "restore-uses-existing-route-and-record-returns-to-active-list");
        await api.RecycleTeamLutAsync(id);
        handler.DenyDelete = true;
        try { await api.PermanentlyDeleteTeamLutAsync(id); throw new Exception("403 was ignored"); }
        catch (AssetLibraryApiException e)
        { Need(e.StatusCode == HttpStatusCode.Forbidden && handler.Items.Any(x => x.Id == id), "delete-permission-failure-is-surfaced-without-removing-record"); }
        handler.DenyDelete = false;
        await api.PermanentlyDeleteTeamLutAsync(id);
        Need(handler.Items.All(x => x.Id != id) && handler.SuccessfulDeletes == 1,
            "confirmed-permanent-delete-uses-existing-id-route-once");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "LUT_RECYCLE_CLIENT_RESULT.json"), JsonSerializer.Serialize(new {
            status="PASS", checks=4, networkRequests=0, productionChanges=false,
            boundary="in-process HTTP fixture verifies client protocol; existing server permissions are unchanged"
        },new JsonSerializerOptions{WriteIndented=true}));
        return 0;
    }
    private static void Need(bool ok,string name)
    { if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name); }
    private sealed class LutHandler : HttpMessageHandler
    {
        public List<TeamLutSummary> Items { get; } = Enumerable.Range(0,201).Select(i=>new TeamLutSummary(
            Guid.NewGuid(),Guid.NewGuid(),"synthetic-"+i,"fixture.cube",null,12,"SYNTHETIC",true,1,
            TeamLutState.Recycled,new(Guid.NewGuid(),"fixture","fixture"),DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,DateTimeOffset.UtcNow.AddDays(15))).ToList();
        public int Reads,SuccessfulDeletes;
        public bool DenyDelete;
        private static HttpResponseMessage Json(object value)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(value),Encoding.UTF8,"application/json")};
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            var uri=request.RequestUri!;
            if(request.Method==HttpMethod.Get && uri.AbsolutePath=="/api/luts")
            {
                Reads++;
                var q=uri.Query.TrimStart('?').Split('&',StringSplitOptions.RemoveEmptyEntries).Select(x=>x.Split('=',2)).ToDictionary(x=>x[0],x=>Uri.UnescapeDataString(x[1]));
                var state=q.GetValueOrDefault("state")=="recycled"?TeamLutState.Recycled:TeamLutState.Active;
                var number=int.Parse(q["page"]);var size=int.Parse(q["pageSize"]);
                var all=Items.Where(x=>x.State==state).ToArray();
                return Task.FromResult(Json(new ApiPage<TeamLutSummary>(all.Skip((number-1)*size).Take(size).ToArray(),number,size,all.Length)));
            }
            var parts=uri.AbsolutePath.Split('/',StringSplitOptions.RemoveEmptyEntries);
            if(parts.Length<3 || parts[0]!="api" || parts[1]!="luts" || !Guid.TryParse(parts[2],out var id))throw new Exception("Unexpected fixture route");
            var index=Items.FindIndex(x=>x.Id==id);if(index<0)return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if(request.Method==HttpMethod.Post && parts.Length==4 && parts[3]=="restore")
            {Items[index]=Items[index] with{State=TeamLutState.Active,RecycledAt=null,PurgeAfter=null};return Task.FromResult(Json(Items[index]));}
            if(request.Method==HttpMethod.Delete && parts.Length==3)
            {Items[index]=Items[index] with{State=TeamLutState.Recycled,RecycledAt=DateTimeOffset.UtcNow};return Task.FromResult(Json(Items[index]));}
            if(request.Method==HttpMethod.Delete && parts.Length==4 && parts[3]=="permanent")
            {
                if(DenyDelete)return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden){Content=new StringContent("{\"code\":\"permission_denied\"}",Encoding.UTF8,"application/json")});
                if(Items[index].State!=TeamLutState.Recycled)throw new Exception("Fixture deletion requires recycle first");
                Items.RemoveAt(index);SuccessfulDeletes++;return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }
            throw new Exception("Unexpected fixture mutation");
        }
    }
}
