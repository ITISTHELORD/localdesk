namespace LocalDesk;
internal static class McpPlanBatch
{
    internal static async Task Run(string[] states,Func<int,CancellationToken,Task<string>> step,Action changed,CancellationToken ct){
        if(states.Length is <1 or >5||states.Any(s=>s is not ("Pending" or "Completed" or "Uncertain")))throw new IOException("Invalid tool batch state.");
        if(states.Contains("Uncertain"))throw new IOException("A call's outcome is uncertain; inspect it before creating a new plan.");
        for(int i=0;i<states.Length;i++){
            ct.ThrowIfCancellationRequested();
            if(states[i]=="Completed")continue;
            states[i]="Uncertain";changed();
            string result=await step(i,ct);
            if(result=="Declined"){states[i]="Pending";changed();return;}
            if(result!="Completed"){changed();return;}
            states[i]="Completed";changed();
        }
    }
    internal static async Task Check(CancellationToken ct){
        string[] states=["Completed","Pending","Pending"];int calls=0;
        await Run(states,(i,_)=>{calls++;if(i==0)throw new IOException("Completed call repeated.");return Task.FromResult(i==1?"Declined":"Completed");},()=>{},ct);
        if(calls!=1||states[1]!="Pending"||states[2]!="Pending")throw new IOException("Declined tool batch continued.");
        await Run(states,(i,_)=>Task.FromResult(i==1?"Uncertain":"Completed"),()=>{},ct);
        if(states[1]!="Uncertain"||states[2]!="Pending")throw new IOException("Failed tool batch continued.");
        bool blocked=false;try{await Run(states,(_,_)=>throw new IOException("Unexpected call"),()=>{},ct);}catch(IOException e) when(e.Message.StartsWith("A call's outcome")){blocked=true;}
        if(!blocked)throw new IOException("Uncertain call repeated.");
        states=["Pending","Pending"];calls=0;
        using var cancel=new CancellationTokenSource();
        try{await Run(states,(_,t)=>{calls++;cancel.Cancel();t.ThrowIfCancellationRequested();return Task.FromResult("Completed");},()=>{},cancel.Token);}
        catch(OperationCanceledException){}
        if(calls!=1||states[0]!="Uncertain"||states[1]!="Pending")throw new IOException("Interrupted dispatch state fixture.");
    }
}
