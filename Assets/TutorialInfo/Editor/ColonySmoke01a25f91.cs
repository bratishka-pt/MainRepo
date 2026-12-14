using System;
using System.Reflection;
using ColonyPrototype;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
public static class ColonySmoke01a25f91
{
    const string Key = "ColonySmoke01a25f91";
    static double deadline;
    static int stage, frame;
    static ColonyRuntime game;
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    public static void Run()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");
        SessionState.SetBool(Key,true);
        Setup();
        EditorApplication.EnterPlaymode();
    }
    [InitializeOnLoadMethod]
    static void Setup()
    {
        if (!SessionState.GetBool(Key,false)) return;
        deadline=EditorApplication.timeSinceStartup+80;
        EditorApplication.update-=Step;
        EditorApplication.update+=Step;
    }
    static void Assert(bool check,string msg) { if (!check) throw new Exception(msg); Debug.Log("SMOKE OK "+msg); }
    static void Step()
    {
        try {
            if (EditorApplication.timeSinceStartup>deadline) throw new Exception("Timeout");
            if (!EditorApplication.isPlaying || Time.frameCount < frame + 5) return;
            frame=Time.frameCount;
            if (stage++ == 0) {
                game = UnityEngine.Object.FindAnyObjectByType<ColonyRuntime>();
                Assert(game!=null,"scene loaded");
                game.StartSolo(777123);
                Assert(game.State.population==20 && game.State.housingCapacity==20,"20/20");
                var cam=UnityEngine.Object.FindAnyObjectByType<CameraMovement>();
                game.SelectBuilding(BuildingKind.Housing);
                Assert(cam.CancelMapTool() && !game.IsPlacing && !cam.CancelMapTool(),"right-click priority");
                game.Send(new ColonyCommand{kind=CommandKind.Place, building=BuildingKind.Housing,x=53,z=53});
                Assert(game.State.population==20 && game.State.bricks==300,"housing costs");
                var hud=typeof(ColonyRuntime).GetField("hud",Flags).GetValue(game);
                typeof(ColonyHud).GetField("resourcesOpen",Flags).SetValue(hud,true);
                game.ToggleDemolition();
                typeof(ColonyRuntime).GetField("selectedBuildingId",Flags).SetValue(game,game.State.buildings[0].id);
            } else if(stage==2) {
                var snapshot=JsonUtility.FromJson<ColonyState>(JsonUtility.ToJson(game.State));
                Assert(snapshot.today.bricksOut==200 && snapshot.today.residentsOut==0 && snapshot.buildings[0].id==game.InspectedBuilding.id,"snapshot");
                game.ConfirmDemolition(game.InspectedBuilding.id,0);
                Assert(game.State.bricks==500 && game.State.population==20 && game.State.buildings.Count==0,"blueprint refund");
                game.Send(new ColonyCommand{kind=CommandKind.Place, building=BuildingKind.Farm,x=53,z=53});
                var sim=(ColonySimulation)typeof(ColonyRuntime).GetField("simulation",Flags).GetValue(game);
                game.Send(new ColonyCommand{kind=CommandKind.TogglePause});
                for(int i=0;i<2400 && game.State.farmWorkersPresent==0;i++) sim.AdvanceLogistics(.125f);
                Assert(game.State.farmWorkersPresent>0,"farm supplied and staffed");
                for(int j=0;j<3;j++){for(int i=0;i<130;i++)sim.AdvanceLogistics(.125f);sim.Advance();}
                game.Send(new ColonyCommand{kind=CommandKind.TogglePause});
                Assert(game.State.lastDay.basicIn==12 && game.State.lastDay.basicOut==20 && game.State.lastDay.wasteOutFifths==15,"day totals");
                game.ToggleDemolition();
                typeof(ColonyRuntime).GetField("selectedBuildingId",Flags).SetValue(game,game.State.buildings[0].id);
            } else if(stage==3) {
                game.ConfirmDemolition(game.InspectedBuilding.id,60);
                Assert(game.State.bricks==320 && game.State.farmCapacity==0 && game.State.buildings.Count==0,"paid demolition");
                game.Leave();
            } else {
                Debug.Log("COLONY_SMOKE_PASS");
                SessionState.EraseBool(Key);
                EditorApplication.Exit(0);
            }
        } catch(Exception e) {Debug.LogException(e);SessionState.EraseBool(Key);EditorApplication.Exit(1);}
    }
}
