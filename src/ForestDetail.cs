#if FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.IO;
using Alta.Static;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;

namespace ForestRewrite {
 // A player's own choice for how much forest scenery their game draws.
 // Look-only: nothing here touches collision, terrain or anything the server tracks,
 // so two players can use different settings side by side.
 public sealed partial class ForestRewriteMod {
  sealed class DetailPiece {
   public GameObject Root;public bool Small,Live=true;public uint Pick;
   public readonly List<Action> Undo=new List<Action>();
  }
  static readonly string[] detailRows={"Small plants","Scenery shadows","Distant detail","Far trees"};
  static readonly string[][] detailChoices={new[]{"All","Half","None"},new[]{"On","Off"},new[]{"Full","Medium","Low"},new[]{"On","Off"}};
  static readonly int[] detailValues={0,0,0,0};
  static readonly Dictionary<StaticEnvironmentPieceInstance,DetailPiece> detailPieces=new Dictionary<StaticEnvironmentPieceInstance,DetailPiece>();
  static readonly Queue<DetailPiece> detailQueue=new Queue<DetailPiece>();
  static bool detailLoaded,detailLegacyKeys=true;
  static int detailRow,detailHidden,detailShadows,detailLods;
  static float detailNextReport;static bool detailLabChanged,detailLabChange;
  static float detailMenuUntil;
  static GameObject detailMenu;static TextMesh detailText;

  static string DetailFile=>Path.Combine(directory,"client-detail.txt");

  static void LoadForestDetail() {
   detailLoaded=true;
   try {
    if(File.Exists(DetailFile))foreach(var line in File.ReadAllLines(DetailFile)) {
     var parts=line.Split('=');if(parts.Length!=2)continue;
     int row=parts[0].Trim()=="plants"?0:parts[0].Trim()=="shadows"?1:parts[0].Trim()=="distance"?2:parts[0].Trim()=="fartrees"?3:-1;
     if(row>=0 && int.TryParse(parts[1].Trim(),out int value))detailValues[row]=Mathf.Clamp(value,0,detailChoices[row].Length-1);
    }
    // Lab only: "plants,shadows,distance,fartrees", for example "2,1,2,1".
    var lab=Environment.GetEnvironmentVariable("FOREST_LAB_DETAIL");
    if(!string.IsNullOrEmpty(lab)) {
     var parts=lab.Split(',');
     for(int i=0;i<parts.Length && i<detailValues.Length;i++)if(int.TryParse(parts[i],out int value))detailValues[i]=Mathf.Clamp(value,0,detailChoices[i].Length-1);
    }
   }catch(Exception e){MelonLogger.Warning("FOREST_DETAIL_LOAD_FAILED "+e.Message);}
   if(Environment.GetEnvironmentVariable("FOREST_LAB_DETAIL_MENU")=="1")detailMenuUntil=float.MaxValue;
   detailLabChange=Environment.GetEnvironmentVariable("FOREST_LAB_DETAIL_CHANGE")=="1";
   MelonLogger.Msg($"FOREST_DETAIL plants={detailValues[0]} shadows={detailValues[1]} distance={detailValues[2]} fartrees={detailValues[3]}");
  }
  static void SaveForestDetail() {
   try {
    Directory.CreateDirectory(directory);
    File.WriteAllLines(DetailFile,new[]{"plants="+detailValues[0],"shadows="+detailValues[1],"distance="+detailValues[2],"fartrees="+detailValues[3]});
   }catch(Exception e){MelonLogger.Warning("FOREST_DETAIL_SAVE_FAILED "+e.Message);}
  }

  // Called for every forest scenery piece as it appears, before the pooled-piece restore is registered,
  // so this undo always runs first and hands the piece back exactly as it was received.
  static void TrackForestDetail(StaticEnvironmentPieceInstance piece,GameObject root) {
   if(!detailLoaded)LoadForestDetail();
   if(detailPieces.ContainsKey(piece))return;
   var at=root.transform.position;
   uint pick=unchecked((uint)Mathf.FloorToInt(at.x*4)*73856093u ^ (uint)Mathf.FloorToInt(at.z*4)*19349663u);
   pick^=pick>>16;pick=unchecked(pick*2246822519u);pick^=pick>>13;
   var entry=new DetailPiece{Root=root,Small=SmallDecoration(root),Pick=pick};
   detailPieces.Add(piece,entry);
   Action released=null;
   released=()=>{UndoForestDetail(entry);entry.Live=false;detailPieces.Remove(piece);piece.Released-=released;};
   piece.Released+=released;
   ApplyForestDetail(entry);
  }
  static void UndoForestDetail(DetailPiece entry) {
   foreach(var undo in entry.Undo)undo();
   entry.Undo.Clear();
  }
  static void ApplyForestDetail(DetailPiece entry) {
   UndoForestDetail(entry);
   if(!entry.Live || !entry.Root)return;
   int plants=detailValues[0],shadows=detailValues[1],distance=detailValues[2];
   if(plants==0 && shadows==0 && distance==0)return;
   var renderers=entry.Root.GetComponentsInChildren<Renderer>(true);
   if(entry.Small && (plants==2 || (plants==1 && (entry.Pick&1)==0))) {
    foreach(var renderer in renderers) {
     if(renderer.forceRenderingOff)continue;
     var hidden=renderer;hidden.forceRenderingOff=true;entry.Undo.Add(()=>{if(hidden)hidden.forceRenderingOff=false;});
    }
    detailHidden++;return;
   }
   if(shadows==1)foreach(var renderer in renderers) {
    if(renderer.shadowCastingMode==ShadowCastingMode.Off)continue;
    var caster=renderer;var original=caster.shadowCastingMode;
    caster.shadowCastingMode=ShadowCastingMode.Off;entry.Undo.Add(()=>{if(caster)caster.shadowCastingMode=original;});
    detailShadows++;
   }
   if(distance>0) {
    float gain=distance>=2?1.8f:1.35f;
    foreach(var group in entry.Root.GetComponentsInChildren<LODGroup>(true)) {
     var basis=group.GetLODs();if(basis.Length<2)continue;
     var lods=(LOD[])basis.Clone();
     // Switch to the authored simpler models sooner. The final culling distance is left alone.
     float ceiling=.99f;bool ordered=true;
     for(int i=0;i<lods.Length-1;i++) {
      float height=Mathf.Min(ceiling,lods[i].screenRelativeTransitionHeight*gain);
      lods[i].screenRelativeTransitionHeight=height;ceiling=height-.005f;
     }
     for(int i=1;i<lods.Length;i++)if(lods[i].screenRelativeTransitionHeight>=lods[i-1].screenRelativeTransitionHeight)ordered=false;
     if(!ordered)continue;
     var owner=group;owner.SetLODs(lods);entry.Undo.Add(()=>{if(owner)owner.SetLODs(basis);});
     detailLods++;
    }
   }
  }
  static void ChangeForestDetail(int row,int step) {
   int count=detailChoices[row].Length;
   detailValues[row]=((detailValues[row]+step)%count+count)%count;
   SaveForestDetail();
   if(row==3){MelonLogger.Msg("FOREST_DETAIL fartrees="+detailValues[3]);return;} // no scenery pieces to revisit
   detailQueue.Clear();
   foreach(var entry in detailPieces.Values)detailQueue.Enqueue(entry);
   detailHidden=detailShadows=detailLods=0;
   MelonLogger.Msg($"FOREST_DETAIL plants={detailValues[0]} shadows={detailValues[1]} distance={detailValues[2]} pieces={detailQueue.Count}");
  }

  static bool DetailKey(KeyCode key) {
   if(detailLegacyKeys) {
    try { return Input.GetKeyDown(key); }
    catch(Exception) { detailLegacyKeys=false; }
   }
   var board=UnityEngine.InputSystem.Keyboard.current;if(board==null)return false;
   switch(key) {
    case KeyCode.F9:return board.f9Key.wasPressedThisFrame;
    case KeyCode.UpArrow:return board.upArrowKey.wasPressedThisFrame;
    case KeyCode.DownArrow:return board.downArrowKey.wasPressedThisFrame;
    case KeyCode.LeftArrow:return board.leftArrowKey.wasPressedThisFrame;
    case KeyCode.RightArrow:return board.rightArrowKey.wasPressedThisFrame;
    default:return false;
   }
  }
  static void UpdateForestDetail() {
   if(!detailLoaded)LoadForestDetail();
   // Spread a settings change over frames; a busy forest holds thousands of pieces.
   if(detailQueue.Count>0) {
    var timer=System.Diagnostics.Stopwatch.StartNew();
    while(detailQueue.Count>0 && timer.Elapsed.TotalMilliseconds<1.5)ApplyForestDetail(detailQueue.Dequeue());
    if(detailQueue.Count==0)MelonLogger.Msg($"FOREST_DETAIL_APPLIED pieces={detailPieces.Count} plantsHidden={detailHidden} shadowsOff={detailShadows} lodGroups={detailLods}");
   }
   if(Time.unscaledTime>detailNextReport && detailQueue.Count==0) {
    detailNextReport=Time.unscaledTime+30;
    if(detailHidden+detailShadows+detailLods>0)MelonLogger.Msg($"FOREST_DETAIL_STATE pieces={detailPieces.Count} plantsHidden={detailHidden} shadowsOff={detailShadows} lodGroups={detailLods}");
    detailHidden=detailShadows=detailLods=0;
   }
   // Lab only: exercise a live change once scenery is up.
   if(detailLabChange && !detailLabChanged && detailPieces.Count>=200 && detailQueue.Count==0){detailLabChanged=true;MelonLogger.Msg($"FOREST_DETAIL_STATE pieces={detailPieces.Count} plantsHidden={detailHidden} shadowsOff={detailShadows} lodGroups={detailLods}");ChangeForestDetail(0,1);}
   bool open=Time.unscaledTime<detailMenuUntil;
   if(DetailKey(KeyCode.F9)){open=!open;detailMenuUntil=open?Time.unscaledTime+20:0;}
   else if(open) {
    int rows=detailRows.Length;bool used=true;
    if(DetailKey(KeyCode.UpArrow))detailRow=(detailRow+rows-1)%rows;
    else if(DetailKey(KeyCode.DownArrow))detailRow=(detailRow+1)%rows;
    else if(DetailKey(KeyCode.LeftArrow))ChangeForestDetail(detailRow,-1);
    else if(DetailKey(KeyCode.RightArrow))ChangeForestDetail(detailRow,1);
    else used=false;
    if(used && detailMenuUntil<float.MaxValue)detailMenuUntil=Time.unscaledTime+20;
   }
   ShowForestDetailMenu(open);
  }
  static void ShowForestDetailMenu(bool open) {
   if(!open){if(detailMenu && detailMenu.activeSelf)detailMenu.SetActive(false);return;}
   var eye=Camera.main;
   if(!eye)foreach(var camera in Camera.allCameras)if(camera && camera.isActiveAndEnabled){eye=camera;break;}
   if(!eye)return;
   if(!detailMenu) {
    try { BuildForestDetailMenu(); }
    catch(Exception e){MelonLogger.Warning("FOREST_DETAIL_MENU_FAILED "+e.Message);detailMenuUntil=0;return;}
   }
   if(detailMenu.transform.parent!=eye.transform) {
    MelonLogger.Msg("FOREST_DETAIL_MENU_READY camera="+eye.name);
    // Held in front of the face, a little below eye level.
    detailMenu.transform.SetParent(eye.transform,false);
    detailMenu.transform.localPosition=new Vector3(0,-.06f,.85f);
    detailMenu.transform.localRotation=Quaternion.identity;
    int layer=0;for(int i=0;i<32;i++)if((eye.cullingMask&(1<<i))!=0){layer=i;break;}
    foreach(var part in detailMenu.GetComponentsInChildren<Transform>(true))part.gameObject.layer=layer;
   }
   if(!detailMenu.activeSelf)detailMenu.SetActive(true);
   var text=new System.Text.StringBuilder("<b>FOREST DETAIL</b>\n\n");
   for(int i=0;i<detailRows.Length;i++) {
    string line=detailRows[i]+":  < "+detailChoices[i][detailValues[i]]+" >";
    text.Append(i==detailRow?"<color=#ffd060>"+line+"</color>":line).Append('\n');
   }
   text.Append("\n<size=34>Up / Down choose    Left / Right change    F9 close</size>");
   detailText.text=text.ToString();
  }
  static void BuildForestDetailMenu() {
   detailMenu=new GameObject("Forest detail menu");
   UnityEngine.Object.DontDestroyOnLoad(detailMenu);
   var font=Resources.GetBuiltinResource<Font>("Arial.ttf");
   var shader=Shader.Find("Sprites/Default");
   if(shader) {
    var back=GameObject.CreatePrimitive(PrimitiveType.Quad);
    UnityEngine.Object.Destroy(back.GetComponent<Collider>());
    back.name="Panel";back.transform.SetParent(detailMenu.transform,false);
    back.transform.localPosition=new Vector3(0,0,.004f);back.transform.localScale=new Vector3(.52f,.3f,1);
    var paint=new Material(shader){color=new Color(.05f,.07f,.06f,.88f),renderQueue=4000};
    var panel=back.GetComponent<MeshRenderer>();panel.sharedMaterial=paint;
    panel.shadowCastingMode=ShadowCastingMode.Off;panel.receiveShadows=false;
   }
   var words=new GameObject("Words");words.transform.SetParent(detailMenu.transform,false);
   detailText=words.AddComponent<TextMesh>();
   detailText.font=font;detailText.fontSize=48;detailText.characterSize=.0052f;
   detailText.anchor=TextAnchor.MiddleCenter;detailText.alignment=TextAlignment.Center;
   detailText.color=new Color(.93f,.92f,.86f);detailText.richText=true;
   var ink=words.GetComponent<MeshRenderer>();
   ink.sharedMaterial=new Material(font.material){renderQueue=4001};
   ink.shadowCastingMode=ShadowCastingMode.Off;ink.receiveShadows=false;
  }
 }
}
#endif
