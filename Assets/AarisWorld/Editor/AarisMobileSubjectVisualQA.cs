using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Unity.Profiling;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;
using Object=UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    // Native Unity photos of the real authored assets and production finish
    // factories under a fixed, reproducible neutral daylight studio.
    public static class AarisMobileSubjectVisualQA
    {
        private const BindingFlags Priv=BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
        private static string dir;
        private static Camera camera;
        private static readonly List<string> report=new List<string>();
        private static void Require(bool ok,string label)
        {
            report.Add((ok?"PASS ":"FAIL ")+label);
            if(!ok) throw new InvalidOperationException(label);
        }
        private static Bounds BoundsOf(GameObject root)
        {
            var rs=root.GetComponentsInChildren<Renderer>(true);
            bool any=false;Bounds b=default;
            foreach(var r in rs)
            {
                if(!r.enabled || !r.gameObject.activeInHierarchy || r is LineRenderer) continue;
                if(r.bounds.size.sqrMagnitude<.000001f)continue;
                if(!any){b=r.bounds;any=true;}else b.Encapsulate(r.bounds);
            }
            Require(any,root.name+" has native renderer bounds");
            return b;
        }
        private static void Fit(GameObject root,float extent,bool height)
        {
            Bounds b=BoundsOf(root);
            float scale=extent/(height?b.size.y:Mathf.Max(b.size.x,b.size.z));
            root.transform.localScale*=scale;
            b=BoundsOf(root);
            root.transform.position+=new Vector3(-b.center.x,-b.min.y,-b.center.z);
        }
        private static void Photo(GameObject root,string name,Vector3 direction,float factor=1f)
        {
            Bounds b=BoundsOf(root);
            float size=Mathf.Max(b.size.x,Mathf.Max(b.size.y,b.size.z));
            Vector3 target=b.center;
            camera.transform.position=target+direction.normalized*size*factor*2.05f;
            camera.transform.LookAt(target);
            var rt=RenderTexture.GetTemporary(900,540,24,RenderTextureFormat.ARGB32);
            var old=RenderTexture.active;
            var tex=new Texture2D(900,540,TextureFormat.RGB24,false);
            try
            {
                camera.targetTexture=rt;
                root.SetActive(false);
                camera.Render();
                RenderTexture.active=rt;
                tex.ReadPixels(new Rect(0,0,900,540),0,0);tex.Apply();
                var background=tex.GetPixels32();
                root.SetActive(true);
                camera.Render();
                // The shader is synchronous and the first draw prefills
                // material bindings and streamed texture data after activation.
                camera.Render();
                RenderTexture.active=rt;
                tex.ReadPixels(new Rect(0,0,900,540),0,0);
                tex.Apply();
                var px=tex.GetPixels32();int magenta=0,foreground=0,crushedPaint=0;
                for(int i=0;i<px.Length;i++)
                {
                    var c=px[i];var bg=background[i];
                    if(c.r>220 && c.b>220 && c.g<50)magenta++;
                    if(c.r<=3 && c.g<=3 && c.b<=3)crushedPaint++;
                    if(Math.Abs(c.r-bg.r)+Math.Abs(c.g-bg.g)+Math.Abs(c.b-bg.b)>24)foreground++;
                }
                Require(foreground>px.Length/400,name+" visible native subject pixels="+foreground);
                Require(magenta<20,name+" no error-magenta pixels");
                File.WriteAllBytes(Path.Combine(dir,name+".png"),tex.EncodeToPNG());
                if (name == "gt_upgraded")
                    Require(crushedPaint < 60, name + " no crushed paint in daylight: " + crushedPaint);
            }
            finally
            {
                camera.targetTexture=null;RenderTexture.active=old;
                Object.DestroyImmediate(tex);RenderTexture.ReleaseTemporary(rt);
            }
        }
        private static void Setup()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            RenderSettings.ambientMode=AmbientMode.Trilight;
            RenderSettings.ambientSkyColor=new Color(.65f,.70f,.77f);
            RenderSettings.ambientEquatorColor=new Color(.39f,.43f,.46f);
            RenderSettings.ambientGroundColor=new Color(.23f,.24f,.23f);
            RenderSettings.ambientIntensity=1f;
            RenderSettings.fog=false;
            var sun=new GameObject("QA fixed daylight (not gameplay)").AddComponent<Light>();
            sun.type=LightType.Directional;sun.intensity=1.25f;
            sun.color=new Color(1f,.96f,.87f);sun.shadows=LightShadows.Soft;
            sun.transform.rotation=Quaternion.Euler(47f,-35f,0f);
            RenderSettings.sun=sun;
            var floor=GameObject.CreatePrimitive(PrimitiveType.Plane);
            floor.transform.localScale=Vector3.one*4f;
            floor.transform.position=Vector3.down*.02f;
            var m=new Material(Shader.Find("Universal Render Pipeline/Lit"));
            m.SetColor("_BaseColor",new Color(.27f,.30f,.27f));
            m.SetFloat("_Smoothness",.16f);
            floor.GetComponent<Renderer>().sharedMaterial=m;
            camera=new GameObject("QA native camera").AddComponent<Camera>();
            camera.enabled=false;camera.clearFlags=CameraClearFlags.SolidColor;
            camera.backgroundColor=new Color(.36f,.43f,.51f);
            camera.nearClipPlane=.025f;camera.farClipPlane=100f;
            camera.fieldOfView=35f;camera.aspect=900f/540f;camera.allowHDR=false;
        }
        private static void Loot()
        {
            Require(AarisWeaponCatalog.TryLoad(),"production weapon catalogue loaded");
            var go=new GameObject("QA actual floor weapon");
            var pickup=go.AddComponent<AarisWeaponPickup>();
            Require(pickup.Initialize(new AarisWeaponState(AarisWeaponCatalog.Get("AssaultRifle"),123u),5),"actual M4A1 pickup initialization");
            var renderers=go.GetComponentsInChildren<Renderer>(true);
            var originals=new List<Material[]>();
            var stock=new List<Material>();
            bool custom=false;
            foreach(var r in renderers)
            {
                var mats=r.sharedMaterials;originals.Add(mats);
                var copy=(Material[])mats.Clone();
                for(int i=0;i<copy.Length;i++)if(copy[i]!=null && copy[i].shader.name=="Aaris/Mobile Subject Lit")
                {
                    custom=true;var m=new Material(copy[i]);m.shader=Shader.Find("Universal Render Pipeline/Lit");
                    m.shaderKeywords=copy[i].shaderKeywords;
                    m.SetColor("_BaseColor",Color.white);
                    stock.Add(m);copy[i]=m;
                }
                r.sharedMaterials=copy;
            }
            Require(custom,"production weapon uses subject finish");
            // Held and floor weapons share one calibrated cached material.
            // Pickups retain all authored maps without an exposure/gloss jump.
            Material ground = originals.SelectMany(slots => slots)
                .First(mat => mat != null && mat.shader.name == "Aaris/Mobile Subject Lit" &&
                    mat.IsKeywordEnabled("_AARIS_WEAPON_FINISH"));
            var inventory = typeof(AarisWeaponInventory);
            var authored = (Material)inventory.GetMethod("AuthoredPbrFinish", Priv)
                .Invoke(null, new object[] { pickup.Spec, ground });
            Require(ReferenceEquals(ground, authored),
                "native floor and held finish share one cached material");
            var line=go.GetComponentInChildren<LineRenderer>(true);
            Require(line != null, "production pickup has one range-gated marker");
            line.enabled = false;
            Photo(go,"loot_stock_closeup",new Vector3(-1,.9f,-1.7f),.65f);
            line.enabled = true;
            Photo(go,"loot_stock_control",new Vector3(-1,1.05f,-1.7f),.75f);
            for(int i=0;i<renderers.Length;i++)renderers[i].sharedMaterials=originals[i];
            line.enabled = false;
            Photo(go,"loot_upgraded_closeup",new Vector3(-1,.9f,-1.7f),.65f);
            if(line!=null)line.enabled=true;
            Photo(go,"loot_upgraded",new Vector3(-1,1.05f,-1.7f),.75f);
            Photo(go,"loot_distance",new Vector3(-1,.38f,-1.7f),3.8f);
            Object.DestroyImmediate(go);
            foreach(var m in stock)Object.DestroyImmediate(m);
            var sidearmRoot = new GameObject("QA compact sidearm");
            var sidearm = sidearmRoot.AddComponent<AarisWeaponPickup>();
            Require(sidearm.Initialize(new AarisWeaponState(AarisWeaponCatalog.Get("Pistol"), 41u), 7),
                "production compact sidearm initializes");
            bool coatedSlide = false;
            foreach (var renderer in sidearmRoot.GetComponentsInChildren<MeshRenderer>())
                foreach (var slot in renderer.sharedMaterials)
                    if (slot != null && slot.shader.name == "Aaris/Mobile Subject Lit") coatedSlide = true;
            Require(coatedSlide, "compact sidearm uses subject finish");
            Object.DestroyImmediate(sidearmRoot);
            var crateHost = new GameObject("QA ammo crate factory");
            crateHost.SetActive(false);
            var crates = crateHost.AddComponent<AarisDeathCrateWorld>();
            var crate = (GameObject)typeof(AarisDeathCrateWorld).GetMethod("CreateVisual", Priv).Invoke(crates, null);
            crate.transform.SetParent(null, false);
            crate.transform.Find("Vertical loot marker").gameObject.SetActive(false);
            Photo(crate, "ammo_crate", new Vector3(-1, .9f, -1.5f), .95f);
            Object.DestroyImmediate(crate);
            Object.DestroyImmediate(crateHost);
            var create=typeof(AarisOfflineTacticalHUD).GetMethod("CreateMedicalVisual",Priv);
            foreach(bool helmet in new[]{false,true})
            {
                var supply=(GameObject)create.Invoke(null,new object[]{helmet});
                Require(supply.GetComponentsInChildren<Collider>(true).Length==0,"supply has no physics collider");
                var f=supply.GetComponent<MeshFilter>();
                Require(f!=null && f.sharedMesh.subMeshCount == 1,"shared render-only supply mesh");
                var duplicate=(GameObject)create.Invoke(null,new object[]{helmet});
                Require(duplicate.GetComponent<MeshFilter>().sharedMesh==f.sharedMesh,"supply mesh is reused");
                Object.DestroyImmediate(duplicate);
                Photo(supply,helmet?"helmet_upgraded":"medkit_upgraded",new Vector3(-1,1.1f,-1.6f),.9f);
                Object.DestroyImmediate(supply);
            }
        }
        private static void Vehicle(string path,string label)
        {
            var src=Resources.Load<GameObject>(path);
            Require(src!=null,label+" actual model loaded");
            var go=Object.Instantiate(src);
            var b=BoundsOf(go);
            if(b.size.y>Mathf.Max(b.size.x,b.size.z)*1.3f)
                go.transform.rotation=Quaternion.Euler(-90f,0,0);
            b=BoundsOf(go);
            if(b.size.x>b.size.z*1.1f)go.transform.rotation=Quaternion.Euler(0,90,0)*go.transform.rotation;
            Fit(go,4.35f,false);
            var host=new GameObject("QA production material factory");host.SetActive(false);
            var world=host.AddComponent<AarisVehicleWorld>();
            var fn=typeof(AarisVehicleWorld).GetMethod("AuthoredUrpMaterial",Priv);
            Photo(go,label+"_authored_control",new Vector3(-1,.62f,-1.4f),.72f);
            int coated=0;
            foreach(var r in go.GetComponentsInChildren<Renderer>(true))
            {
                var mats=r.sharedMaterials;
                for(int i=0;i<mats.Length;i++)
                {
                    if(mats[i]==null)continue;
                    var result=(Material)fn.Invoke(world,new object[]{mats[i]});
                    if(result!=null)mats[i]=result;
                    if(mats[i].shader.name=="Aaris/Mobile Subject Lit")coated++;
                }
                r.sharedMaterials=mats;
            }
            Require(coated>0,label+" production body/opaque glazing finish applied");
            Photo(go,label+"_upgraded",new Vector3(-1,.62f,-1.4f),.72f);
            Object.DestroyImmediate(go);Object.DestroyImmediate(host);
        }
        private static void PlayerMaterials()
        {
            var src=Resources.Load<GameObject>("AarisCharacters/Primary/TacticalSoldier/TacticalSoldier");
            Require(src!=null,"actual main tactical rig loaded");
            var host=new GameObject("QA local finish factory");host.SetActive(false);
            var visual=host.AddComponent<AarisCharacterVisual>();
            var type=typeof(AarisCharacterVisual);
            type.GetField("tacticalSoldierLoaded",Priv).SetValue(visual,true);
            var fn=type.GetMethod("BuildRealisticSoldierMaterial",Priv);
            var distinct=new HashSet<Material>();var smoothness=new HashSet<float>();
            foreach(var r in src.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            foreach(var before in r.sharedMaterials)
            {
                if(before==null || !distinct.Add(before))continue;
                var after=(Material)fn.Invoke(visual,new object[]{before});
                if(after==null || after.shader.name!="Aaris/Mobile Subject Lit")continue;
                Require(after.GetTexture("_BaseMap")==before.GetTexture("_BaseMap") &&
                    after.GetTexture("_BumpMap")==before.GetTexture("_BumpMap"),"player original maps retained");
                Require(ReferenceEquals(after,fn.Invoke(visual,new object[]{before})),"player finish cache reused");
                smoothness.Add(after.GetFloat("_Smoothness"));
            }
            Require(smoothness.Count>=3,"distinct tactical material roughness profiles");
            report.Add("INFO Player pose evidence comes from AarisPlayerSlopeVisualQA in original-scene Play Mode, not isolated BakeMesh.");
            Object.DestroyImmediate(host);
        }
        private static void Bike()
        {
            var src=Resources.Load<GameObject>("AarisVehicles/Authored/AarisRoadBike");
            Require(src!=null,"actual authored roadside motorcycle loaded");
            var host=new GameObject("QA production roadside bike factory");
            var bike=host.AddComponent<AarisRoadsideBikeScenery>();
            var type=typeof(AarisRoadsideBikeScenery);
            type.GetMethod("SetupMaterials",Priv).Invoke(bike,null);
            var go=Object.Instantiate(src);
            var rs=go.GetComponentsInChildren<Renderer>(true);
            var layouts=(Material[][][])type.GetMethod("GetBikePaintLayouts",Priv).Invoke(bike,new object[]{rs});
            int upgraded=0;
            for(int r=0;r<rs.Length;r++)
            {
                if(layouts[0][r]==null)continue;
                rs[r].sharedMaterials=layouts[0][r];
                foreach(var m in layouts[0][r])
                    if(m!=null && m.shader.name=="Aaris/Mobile Subject Lit")upgraded++;
            }
            Require(upgraded>0,"production motorcycle paint and alloy finishes applied");
            Fit(go,2.25f,false);
            Photo(go,"bike_upgraded",new Vector3(-1,.54f,-1.6f),.75f);
            Object.DestroyImmediate(go);Object.DestroyImmediate(host);
        }
        private static void Contacts()
        {
            // Native PhysX fixture, same production contact component. Setup
            // uses reflection only in Editor; the warm loop calls a delegate.
            var type=typeof(AarisWeaponPickup).Assembly.GetType("Aaris.MapReview.AarisSubjectContacts");
            var host=new GameObject("QA contact fixture");host.SetActive(false);
            var contacts=host.AddComponent(type);
            type.GetMethod("Awake",Priv).Invoke(contacts,null);
            var entries=(Array)type.GetField("entries",Priv).GetValue(contacts);
            var root=new GameObject("QA contact subject");
            root.transform.position=Vector3.up*.08f;
            var e=entries.GetValue(0);var et=e.GetType();
            et.GetField("root",Priv).SetValue(e,root.transform);
            et.GetField("size",Priv).SetValue(e,new Vector2(.8f,.65f));
            et.GetField("range",Priv).SetValue(e,22f);
            et.GetField("clearance",Priv).SetValue(e,.20f);
            entries.SetValue(e,0);
            camera.enabled=true;camera.transform.position=new Vector3(0,2,-3);
            camera.transform.LookAt(root.transform.position);
            type.GetField("cameraCache",Priv).SetValue(contacts,camera);
            Physics.SyncTransforms();
            var update=(Action)Delegate.CreateDelegate(typeof(Action),contacts,type.GetMethod("LateUpdate",Priv));
            update();
            var draw=type.GetProperty("LastDrawCount",Priv);
            var probes=type.GetProperty("LastProbeCount",Priv);
            Require((int)draw.GetValue(contacts)==1 && (int)probes.GetValue(contacts)<=2,
                "native floor contact accepted within bounded probe count");
            var leftFoot = new GameObject("QA left ankle").transform;
            var rightFoot = new GameObject("QA right ankle").transform;
            leftFoot.SetParent(root.transform, false);
            rightFoot.SetParent(root.transform, false);
            leftFoot.localPosition = new Vector3(-.16f, .06f, 0f);
            rightFoot.localPosition = new Vector3(.16f, .06f, 0f);
            e = entries.GetValue(0);
            et.GetField("leftFoot", Priv).SetValue(e, leftFoot);
            et.GetField("rightFoot", Priv).SetValue(e, rightFoot);
            entries.SetValue(e, 0);
            update();
            Require((int)draw.GetValue(contacts) == 2, "two planted ankles produce two contacts");
            leftFoot.localPosition += Vector3.up * .40f;
            update();
            Require((int)draw.GetValue(contacts) == 1, "lifted foot no longer draws a ground contact");
            leftFoot.localPosition -= Vector3.up * .40f;
            for(int i=0;i<64;i++)update();
            long before=GC.GetAllocatedBytesForCurrentThread();
            for(int i=0;i<256;i++)update();
            long bytes=GC.GetAllocatedBytesForCurrentThread()-before;
            Require(bytes==0,"256 warmed native contact updates allocate "+bytes+" managed bytes");
            root.transform.position=Vector3.up*3;
            update();
            Require((int)draw.GetValue(contacts)==0,"airborne contact rejected");
            Object.DestroyImmediate(root);Object.DestroyImmediate(host);camera.enabled=false;
        }
        private static void Variants()
        {
            var shader=Shader.Find("Aaris/Mobile Subject Lit");
            Require(shader!=null && shader.isSupported,"subject shader supported");
            foreach(var message in ShaderUtil.GetShaderMessages(shader))
                Require(message.severity!=ShaderCompilerMessageSeverity.Error,"shader message: "+message.message);
            var pass=ShaderUtil.GetShaderData(shader).GetSubshader(0).GetPass(0);
            Require(pass.Name=="SubjectForward","one native forward Lit pass");
            foreach(var platform in new[]{ShaderCompilerPlatform.OpenGLCore,ShaderCompilerPlatform.GLES3x,ShaderCompilerPlatform.Vulkan})
            foreach(var keywords in new[]{new string[0],new[]{"_NORMALMAP"},new[]{"_METALLICSPECGLOSSMAP"},new[]{"_AARIS_WEAPON_FINISH"},new[]{"_AARIS_WEAPON_FINISH","_NORMALMAP","_METALLICSPECGLOSSMAP"},new[]{"_NORMALMAP","_METALLICSPECGLOSSMAP","INSTANCING_ON"},new[]{"_NORMALMAP","_EMISSION","FOG_LINEAR"},new[]{"_AARIS_AIRFRAME","_NORMALMAP","_EMISSION","FOG_LINEAR"}})
            {
                var stage=ShaderType.Vertex;
                var target=platform==ShaderCompilerPlatform.OpenGLCore?BuildTarget.StandaloneLinux64:BuildTarget.Android;
                var v=pass.CompileVariant(stage,keywords,platform,target);
                bool ok=v.Success && v.ShaderData!=null && v.ShaderData.Length>0;
                if(v.Messages!=null)foreach(var m in v.Messages)
                {
                    if(m.severity==ShaderCompilerMessageSeverity.Error){ok=false;report.Add("ERROR "+m.message);}
                }
                Require(ok,platform+" native program "+string.Join("+",keywords));
                if (keywords.Length == 4 && platform == ShaderCompilerPlatform.GLES3x)
                {
                    string glsl = System.Text.Encoding.UTF8.GetString(v.ShaderData);
                    Require(glsl.Contains("#ifdef FRAGMENT") && (glsl.Contains("fwidth") || glsl.Contains("dFdx")),
                        "GLES3 combined program contains airframe fragment edge filtering");
                }
                if(platform==ShaderCompilerPlatform.Vulkan)
                {
                    var fragment=pass.CompileVariant(ShaderType.Fragment,keywords,platform,target);
                    bool errors=false;
                    if(fragment.Messages!=null)foreach(var m in fragment.Messages)
                    {
                        if(m.severity==ShaderCompilerMessageSeverity.Error){errors=true;report.Add("ERROR "+m.message);}
                    }
                    Require(!errors,"Vulkan fragment has no compiler error "+string.Join("+",keywords));
                    report.Add("INFO separate Vulkan fragment bytecode "+(fragment.ShaderData==null?0:fragment.ShaderData.Length));
                }
            }
        }
        private static void ContactVariants()
        {
            var shader = Shader.Find("Aaris/Rival Soft Contact");
            Require(shader != null && shader.isSupported, "instanced ground contact shader supported");
            var pass = ShaderUtil.GetShaderData(shader).GetSubshader(0).GetPass(0);
            var keywords = new[] { "INSTANCING_ON", "FOG_LINEAR" };
            foreach (var platform in new[] { ShaderCompilerPlatform.OpenGLCore,
                ShaderCompilerPlatform.GLES3x, ShaderCompilerPlatform.Vulkan })
            {
                var target = platform == ShaderCompilerPlatform.OpenGLCore ?
                    BuildTarget.StandaloneLinux64 : BuildTarget.Android;
                var vertex = pass.CompileVariant(ShaderType.Vertex, keywords, platform, target);
                Require(vertex.Success && vertex.ShaderData != null && vertex.ShaderData.Length > 0 &&
                    (vertex.Messages == null || vertex.Messages.All(x => x.severity != ShaderCompilerMessageSeverity.Error)),
                    platform + " instanced biased contact shader");
            }
        }

        internal static void PrepareAirfieldPortrait(AarisThirdPersonPlayer player)
        {
            // Surveyed Southern Airfield runway, within the original map.
            var point = WorldFloor(new Vector3(160f, 26f, -464f));
            var capsule = player.GetComponent<CharacterController>();
            capsule.enabled = false;
            Vector3 daylight = RenderSettings.sun != null
                ? -RenderSettings.sun.transform.forward : new Vector3(.7f, 0f, .3f);
            var heading = Quaternion.LookRotation(Vector3.ProjectOnPlane(daylight, Vector3.up).normalized);
            player.transform.SetPositionAndRotation(point + Vector3.up * .14f, heading);
            capsule.enabled = true;
            player.ResumeFromAerialDrop();
            player.CancelAutoSprint();
            player.SetEditorLocomotionQAInput(Vector2.zero);
            var inventory = player.GetComponent<AarisWeaponInventory>();
            if (!inventory.TryPickup(new AarisWeaponState(AarisWeaponCatalog.Get("AssaultRifle"), 61u), out _))
                throw new InvalidOperationException("Review rifle equip failed");
            if (!inventory.HasGun) inventory.ToggleFists();
            Physics.SyncTransforms();
            capsule.Move(Vector3.down * .25f);
        }

        private static GameObject landedKit;
        private static AarisWeaponPickup landedPickup;

        internal static void PlaceLandedLoot(AarisThirdPersonPlayer player)
        {
            var transform = player.transform;
            var forward = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
            var side = Vector3.Cross(Vector3.up, forward);
            var centre = transform.position + forward * 5f;
            landedKit = (GameObject)typeof(AarisOfflineTacticalHUD).GetMethod("CreateMedicalVisual", Priv)
                .Invoke(null, new object[] { false });
            landedKit.transform.position = WorldFloor(centre + side * .57f);

            var rifle = new GameObject("QA production floor pickup");
            rifle.transform.position = WorldFloor(centre - side * .43f);
            landedPickup = rifle.AddComponent<AarisWeaponPickup>();
            if (!landedPickup.Initialize(new AarisWeaponState(AarisWeaponCatalog.Get("AssaultRifle"), 207u), 17))
                throw new InvalidOperationException("Production terrain pickup could not initialize");
        }

        private static Camera CreateAirfieldObserver()
        {
            var observer = new GameObject("QA landed subject camera").AddComponent<Camera>();
            observer.enabled = false;
            observer.clearFlags = CameraClearFlags.Skybox;
            observer.fieldOfView = 47f;
            observer.nearClipPlane = .04f;
            // This QA observer only needs the surrounding airfield. Limit
            // distant terrain work on headless software OpenGL.
            observer.farClipPlane = 420f;
            observer.allowHDR = false;
            observer.allowMSAA = false;
            return observer;
        }

        internal static AarisVehicleMotor CaptureLandedSubjects(AarisThirdPersonPlayer player, string directory,
            bool portraitsOnly = false)
        {
            Directory.CreateDirectory(directory);
            var observer = CreateAirfieldObserver();
            var playerTransform = player.transform;
            var rig = player.GetComponentInChildren<Animator>();
            var hips = rig.GetBoneTransform(HumanBodyBones.Hips);
            var finishes = new HashSet<string>();
            foreach (var skin in rig.GetComponentsInChildren<SkinnedMeshRenderer>(false))
                foreach (var material in skin.sharedMaterials)
                    if (material != null && material.shader.name == "Aaris/Mobile Subject Lit")
                    {
                        var albedo = material.GetTexture("_BaseMap");
                        string meshUv = skin.sharedMesh != null &&
                            skin.sharedMesh.HasVertexAttribute(VertexAttribute.TexCoord0) ? "UV0" : "no UV0";
                        finishes.Add(material.name + " | " + (albedo == null ? "default albedo" : albedo.name)
                            + " | " + meshUv);
                    }
            if (finishes.Count == 0)
                throw new InvalidOperationException("Live player's opaque materials missed the subject pass");
            File.WriteAllLines(Path.Combine(directory, "live-finishes.txt"), finishes);
            var forward = Vector3.ProjectOnPlane(playerTransform.forward, Vector3.up).normalized;
            var side = Vector3.Cross(Vector3.up, forward);
            var focus = hips.position + Vector3.up * .12f;
            WriteWorldPhoto(observer, focus + forward * 2.65f + side * 1.0f + Vector3.up * .55f,
                focus, directory, "soldier_front");
            WriteWorldPhoto(observer, focus - forward * 3.8f + side * .6f + Vector3.up * .8f,
                focus, directory, "soldier_back");
            if (!portraitsOnly)
            {
                var marker = landedPickup.GetComponentInChildren<LineRenderer>();
                if (marker == null || !marker.enabled)
                    throw new InvalidOperationException("Nearby gameplay pickup did not enable the production marker");
                Vector3 subject = (landedKit.transform.position + landedPickup.transform.position) * .5f
                    + Vector3.up * .13f;
                Vector3 angle = (side * .9f - forward * .35f + Vector3.up * .50f).normalized;
                // This observer never drives
                // production visibility. The actual main camera enabled the marker.
                marker.enabled = false;
                landedPickup.transform.Find("Loot centered rotation pivot").localRotation = Quaternion.identity;
                WriteWorldPhoto(observer, subject + angle * 2.5f, subject, directory, "terrain_loot_2m5");
                Vector3 distantEye = subject + angle * 9f;
                WriteWorldPhoto(observer, distantEye, subject, directory, "terrain_loot_9m");
                CaptureHeldFinishControl(observer, distantEye, subject, directory);
                marker.enabled = true;
                WriteWorldPhoto(observer, subject + angle * 9f, subject, directory, "terrain_loot_9m_marker");
                Object.Destroy(landedPickup.gameObject);
                Object.Destroy(landedKit);
            }
            var vehicles = Object.FindObjectsByType<AarisVehicleMotor>(FindObjectsSortMode.None);
            AarisVehicleMotor nearest = null;
            float nearestDistance = float.PositiveInfinity;
            foreach (var vehicle in vehicles)
            {
                float distance = (vehicle.transform.position - playerTransform.position).sqrMagnitude;
                if (distance < nearestDistance)
                {
                    nearest = vehicle;
                    nearestDistance = distance;
                }
            }
            if (nearest != null)
            {
                var car = nearest.transform;
                Vector3 target = car.position + Vector3.up * .38f;
                Vector3 eye = target + car.forward * 5.6f + car.right * 4.8f + Vector3.up * 2.4f;
                WriteWorldPhoto(observer, eye, target, directory, "streamed_vehicle");
            }
            Object.Destroy(observer.gameObject);
            return nearest;
        }

        internal static void PlaceRoadContactFixture(AarisVehicleMotor motor, AarisThirdPersonPlayer player)
        {
            // Move the real streamed car onto the clear runway in Play Mode.
            // The existing WheelColliders settle before the driving sample.
            var body = motor.GetComponent<Rigidbody>();
            Vector3 start = WorldFloor(player.transform.position + Vector3.forward * 7f);
            body.position = start + Vector3.up * .67f;
            body.rotation = Quaternion.identity;
            body.linearVelocity = body.angularVelocity = Vector3.zero;
            body.WakeUp();
            Physics.SyncTransforms();
        }

        internal static bool HasPlantedBoots(AarisThirdPersonPlayer player)
        {
            var capsule = player.GetComponent<CharacterController>();
            if (!capsule.isGrounded) return false;
            var rig = player.GetComponentInChildren<Animator>();
            float floor = capsule.bounds.min.y;
            float left = rig.GetBoneTransform(HumanBodyBones.LeftFoot).position.y - floor;
            float right = rig.GetBoneTransform(HumanBodyBones.RightFoot).position.y - floor;
            return left > -.05f && left < .23f && right > -.05f && right < .23f;
        }

        internal static bool HasRoadContact(AarisVehicleMotor motor)
        {
            return (bool)typeof(AarisVehicleMotor).GetMethod("TryGetWheelShadowPlane", Priv)
                .Invoke(motor, new object[] { Vector3.zero, Vector3.zero });
        }

        internal static ContactPhoto ReviewFootContacts(AarisThirdPersonPlayer player, string directory)
        {
            var rig = player.GetComponentInChildren<Animator>();
            Vector3 left = rig.GetBoneTransform(HumanBodyBones.LeftFoot).position;
            Vector3 right = rig.GetBoneTransform(HumanBodyBones.RightFoot).position;
            Vector3 ankles = (left + right) * .5f;
            Vector3 forward = Vector3.ProjectOnPlane(player.transform.forward, Vector3.up).normalized;
            Vector3 side = Vector3.Cross(Vector3.up, forward);
            Vector3 eye = ankles - forward * 1.9f + side * .72f + Vector3.up * .54f;
            return new ContactPhoto(player.transform, eye, ankles, directory, "feet", 2, false);
        }

        internal static ContactPhoto ReviewRoadContacts(AarisVehicleMotor motor, string directory, bool grounded)
        {
            Transform car = motor.transform;
            Vector3 target = car.position - Vector3.up * .08f;
            Vector3 eye = target - car.forward * 5.6f + car.right * 4.2f + Vector3.up * 1.05f;
            string label = grounded ? "driving" : "airborne";
            File.AppendAllText(Path.Combine(directory, "contact-review.txt"),
                label + " speed_mps=" + motor.TotalSpeedMetresPerSecond.ToString("F2",
                    System.Globalization.CultureInfo.InvariantCulture) + Environment.NewLine);
            return new ContactPhoto(car, eye, target, directory, label, grounded ? 5 : 0, true);
        }

        // The two enabled observers are rendered in the same player frame.
        // The control excludes the isolated batch layer while the contact
        // observer receives the same geometry as a normal game camera.
        internal sealed class ContactPhoto : IDisposable
        {
            // The original scene has no renderers on built-in TransparentFX.
            private const int ReviewLayer = 1;
            private readonly Type type = typeof(AarisWeaponPickup).Assembly
                .GetType("Aaris.MapReview.AarisSubjectContacts");
            private readonly Behaviour contacts;
            private readonly FieldInfo cameraField;
            private readonly Camera originalCamera;
            private readonly Array entries, savedEntries;
            private readonly Type entryType;
            private readonly Camera observer, control;
            private readonly RenderTexture frame, controlFrame;
            private readonly string directory, label;
            private readonly int expectedDraws, firstFrame, originalLayer;
            private readonly bool expectedWheelPlane;
            private int renderedFrame = -1, controlRenderedFrame = -1;
            private int draws, probes;
            private bool fromWheels;

            internal ContactPhoto(Transform root, Vector3 eye, Vector3 target, string directory,
                string label, int expectedDraws, bool expectedWheelPlane)
            {
                this.directory = directory;
                this.label = label;
                this.expectedDraws = expectedDraws;
                this.expectedWheelPlane = expectedWheelPlane;
                contacts = (Behaviour)type.GetField("instance", Priv).GetValue(null);
                if (contacts == null || !contacts.isActiveAndEnabled)
                    throw new InvalidOperationException("No live subject contact renderer");
                cameraField = type.GetField("cameraCache", Priv);
                originalCamera = (Camera)cameraField.GetValue(contacts);
                entries = (Array)type.GetField("entries", Priv).GetValue(contacts);
                entryType = entries.GetType().GetElementType();
                var rootField = entryType.GetField("root", Priv);
                object selected = null;
                foreach (var entry in entries)
                    if ((Transform)rootField.GetValue(entry) == root) { selected = entry; break; }
                if (selected == null) throw new InvalidOperationException("Subject contact was not registered");
                entryType.GetField("nextProbe", Priv).SetValue(selected, 0f);
                savedEntries = (Array)entries.Clone();
                Array.Clear(entries, 0, entries.Length);
                entries.SetValue(selected, 0);

                originalLayer = contacts.gameObject.layer;
                contacts.gameObject.layer = ReviewLayer;
                observer = CreateContactObserver(root, eye, target, out frame);
                observer.cullingMask |= 1 << ReviewLayer;
                if (expectedDraws > 0)
                {
                    control = CreateContactObserver(root, eye, target, out controlFrame);
                    control.cullingMask &= ~(1 << ReviewLayer);
                }
                cameraField.SetValue(contacts, observer);
                firstFrame = Time.frameCount + 1;
                RenderPipelineManager.endCameraRendering += OnCameraRendered;
                observer.enabled = true;
                if (control != null) control.enabled = true;
            }

            private static Camera CreateContactObserver(Transform root, Vector3 eye, Vector3 target,
                out RenderTexture frame)
            {
                var observer = CreateAirfieldObserver();
                observer.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(target - eye));
                observer.transform.SetParent(root, true);
                frame = RenderTexture.GetTemporary(960, 600, 24, RenderTextureFormat.ARGB32);
                observer.targetTexture = frame;
                observer.aspect = (float)frame.width / frame.height;
                return observer;
            }

            private void OnCameraRendered(ScriptableRenderContext context, Camera renderedCamera)
            {
                int frameNumber = Time.frameCount;
                if (frameNumber < firstFrame) return;
                if (renderedCamera == control)
                    controlRenderedFrame = frameNumber;
                if (renderedCamera != observer) return;
                renderedFrame = frameNumber;
                draws = (int)type.GetProperty("LastDrawCount", Priv).GetValue(contacts);
                probes = (int)type.GetProperty("LastProbeCount", Priv).GetValue(contacts);
                fromWheels = (bool)entryType.GetField("wheelPlane", Priv).GetValue(entries.GetValue(0));
            }

            internal bool ReadWhenReady()
            {
                if (renderedFrame < firstFrame || (control != null && controlRenderedFrame != renderedFrame))
                    return false;
                byte[] controlPixels = control == null ? null :
                    WriteWorldPixels(controlFrame, directory, label + "_control");
                byte[] renderedPixels = WriteWorldPixels(frame, directory, label + "_contact");
                if (controlPixels != null && controlPixels.SequenceEqual(renderedPixels))
                    throw new InvalidOperationException(label + " contact batch produced no visible change");
                var selected = entries.GetValue(0);
                string evidence = label + " instances=" + draws + " rays=" + probes +
                    " wheels=" + fromWheels + " rendered_frame=" + renderedFrame;
                if (!expectedWheelPlane)
                {
                    var cap = (CharacterController)entryType.GetField("capsule", Priv).GetValue(selected);
                    var sample = (Vector3)entryType.GetField("sample", Priv).GetValue(selected);
                    var left = (Transform)entryType.GetField("leftFoot", Priv).GetValue(selected);
                    var right = (Transform)entryType.GetField("rightFoot", Priv).GetValue(selected);
                    evidence += " support=" + sample.ToString("F3") + " capsule=" + cap.bounds.min.y.ToString("F3") +
                        " ankle_y=" + left.position.y.ToString("F3") + "," + right.position.y.ToString("F3");
                }
                File.AppendAllText(Path.Combine(directory, "contact-review.txt"), evidence + Environment.NewLine);
                if (draws != expectedDraws || fromWheels != expectedWheelPlane || probes > (expectedWheelPlane ? 0 : 1))
                    throw new InvalidOperationException("Unexpected contact sample: " + evidence);
                return true;
            }

            public void Dispose()
            {
                RenderPipelineManager.endCameraRendering -= OnCameraRendered;
                observer.enabled = false;
                observer.targetTexture = null;
                if (control != null)
                {
                    control.enabled = false;
                    control.targetTexture = null;
                    RenderTexture.ReleaseTemporary(controlFrame);
                    Object.Destroy(control.gameObject);
                }
                Array.Copy(savedEntries, entries, entries.Length);
                cameraField.SetValue(contacts, originalCamera);
                contacts.gameObject.layer = originalLayer;
                RenderTexture.ReleaseTemporary(frame);
                Object.Destroy(observer.gameObject);
            }
        }

        // Photograph the same mesh and pose with the held gun's shared
        // settings, so marker visibility and framing cannot affect the comparison.
        private static void CaptureHeldFinishControl(Camera observer, Vector3 eye,
            Vector3 focus, string directory)
        {
            var renderers = landedPickup.GetComponentsInChildren<MeshRenderer>();
            Material[][] groundSlots = new Material[renderers.Length][];
            for (int i = 0; i < renderers.Length; i++)
                groundSlots[i] = renderers[i].sharedMaterials;
            try
            {
                typeof(AarisWeaponInventory).GetMethod("ApplyTextureAwareWeaponFinish", Priv)
                    .Invoke(null, new object[] { landedPickup.Spec, renderers, false });
                WriteWorldPhoto(observer, eye, focus, directory, "terrain_loot_9m_control");
            }
            finally
            {
                for (int i = 0; i < renderers.Length; i++)
                    renderers[i].sharedMaterials = groundSlots[i];
            }
        }

        private static Vector3 WorldFloor(Vector3 point)
        {
            if (Physics.Raycast(point + Vector3.up * 3f, Vector3.down, out var hit, 12f,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                return hit.point + Vector3.up * .012f;
            throw new InvalidOperationException("No actual map surface at loot review position");
        }

        private static void WriteWorldPhoto(Camera observer, Vector3 eye, Vector3 target,
            string directory, string label)
        {
            observer.transform.position = eye;
            observer.transform.LookAt(target);
            var frame = RenderTexture.GetTemporary(960, 600, 24, RenderTextureFormat.ARGB32);
            try
            {
                observer.targetTexture = frame;
                observer.aspect = (float)frame.width / frame.height;
                observer.Render();
                WriteWorldPixels(frame, directory, label);
            }
            finally
            {
                observer.targetTexture = null;
                RenderTexture.ReleaseTemporary(frame);
            }
        }

        private static byte[] WriteWorldPixels(RenderTexture frame, string directory, string label)
        {
            var pixels = new Texture2D(frame.width, frame.height, TextureFormat.RGB24, false);
            var previous = RenderTexture.active;
            try
            {
                RenderTexture.active = frame;
                pixels.ReadPixels(new Rect(0, 0, frame.width, frame.height), 0, 0);
                pixels.Apply();
                byte[] png = pixels.EncodeToPNG();
                File.WriteAllBytes(Path.Combine(directory, label + ".png"), png);
                return png;
            }
            finally
            {
                RenderTexture.active = previous;
                Object.Destroy(pixels);
            }
        }

        public static void Run()
        {
            dir=Environment.GetEnvironmentVariable("AARIS_ART_QA_DIR")??"/tmp/aaris-visual-qa";
            Directory.CreateDirectory(dir);
            report.Clear();
            bool deferredShaders = ShaderUtil.allowAsyncCompilation;
            // A cold async shader can render a placeholder during the very
            // frame readback. Native art evidence needs the compiled passes.
            ShaderUtil.allowAsyncCompilation = false;
            try
            {
                Require(SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Null,"real native graphics device");
                if (Environment.GetEnvironmentVariable("AARIS_ART_QA_MODE") != "loot-shaders")
                {
                    Setup(); Loot(); Vehicle("AarisVehicles/Authored/1990s-suv", "suv");
                    Vehicle("AarisVehicles/PremiumRoadGT/AarisRoadGT", "gt");
                    Bike(); PlayerMaterials(); Contacts();
                }
                Variants(); ContactVariants();
                report.Add("AARIS_SUBJECT_NATIVE_QA_PASS");
                File.WriteAllLines(Path.Combine(dir,"report.txt"),report);
                Debug.Log("AARIS_SUBJECT_NATIVE_QA_PASS");
                EditorApplication.Exit(0);
            }
            catch(Exception e)
            {
                report.Add(e.ToString());File.WriteAllLines(Path.Combine(dir,"report.txt"),report);
                Debug.LogException(e);EditorApplication.Exit(1);
            }
            finally
            {
                ShaderUtil.allowAsyncCompilation = deferredShaders;
            }
        }
    }
}

namespace Aaris.MapReview.Editor
{
    /// <summary>
    /// The saved launch scene, its real wardrobe portrait and its normal async
    /// world/flight handoff in native Play Mode. One run covers late and early
    /// Start in separate Play sessions; the first session also lands naturally.
    /// Readbacks and explicit GameView renders are deliberately outside any
    /// performance gate. Software rendering is not Android frame-rate evidence.
    /// </summary>
    [InitializeOnLoad]
    public static class AarisLobbyPlayQA
    {
        private const string Key = "AarisLobbyPlayQA", Preference = "aaris.wardrobe.colourway.v1";
        private const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private const BindingFlags StaticFields = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private static AarisMatchLoading loader;
        private static AarisOfflineDrop drop;
        private static AarisThirdPersonPlayer player;
        private static AarisCharacterVisual preview;
        private static GameObject previewRoot;
        private static Camera portraitCamera, matchCamera;
        private static Component lobby;
        private static CanvasGroup cover;
        private static RenderTexture gameFrame, continuousWorldFrame;
        private static readonly Vector2 ReviewSize = new Vector2(1280f, 720f);
        private static readonly Vector2 ContinuousSize = new Vector2(384f, 216f);
        private static bool reducedViewportOwned;
        private static Rect originalGameViewPosition;
        private static Vector2 originalGameViewTarget;
        private static PropertyInfo gameViewTargetSize;
        private static MethodInfo setGameViewSize;
        private static int reducedViewportFrame, lastContinuousSubmission = -1;
        private static int mainCameraEndCallbacks, lastMainCameraEndFrame = -1, lastNaturalCameraEndFrame = -1;
        private static int lastMainCameraWidth, lastMainCameraHeight;
        private static double lastMainCameraEndWall, nextLiveProgress;
        private static int lastLiveStage = -1;
        private static string lastLiveDropPhase;
        private static UniversalRenderer lastPortraitRenderer;
        private static UniversalRendererData portraitRendererAsset;
        private static string portraitRendererSnapshot;
        private static DepthPrimingMode originalPortraitDepthPriming;
        private static bool lastPortraitUsedDepthPriming;
        private static readonly PropertyInfo usesDepthPriming = typeof(ScriptableRenderer)
            .GetProperty("useDepthPriming", InstanceFields);
        private static EditorWindow gameView;
        private static MethodInfo renderGameView;
        private static Report report;
        private static CaseResult sample;
        private static readonly Material[] observedFinishes = new Material[3];
        private static int stage, lastFrame = -1, stageFrame, portraitRenderedFrame = -1;
        private static int gameViewRenderedFrame = -1;
        private static int preparedAircraftId, outfitIndex, readyFrame;
        private static double readyAt, lastPump;
        private static float heldProgress, heldGameTime, descentBegan;
        private static Quaternion portraitRotation;
        private static string pendingFailure;
        private static bool hooksAttached, ending, initialised;
        private static UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset qaPipeline, sourcePipeline;
        private static RenderPipelineAsset originalQualityPipeline, originalDefaultPipeline;
        private static object qaRenderProfile;
        private static MethodInfo restoreRenderProfile;
        private static Light profileSun;
        private static LightShadows originalSunShadows;
        private static bool pipelineReferencesCaptured;
        private static AarisOfflineBRDirector naturalDirector;
        private static AarisOfflineHealth naturalHealth;
        private static AarisRivalPoseFrameObserver naturalObserver;
        private static Array naturalRoster;
        private static NaturalProbe[] naturalProbes;
        private static readonly RaycastHit[] naturalSightHits = new RaycastHit[32];
        private static float naturalBegan, naturalLastSample, naturalNextSample, naturalNextCheckpoint;
        private static float naturalBlockedSince = -1f, naturalDetourUntil, naturalHeading, naturalLookGain;
        private static float naturalEscapeUntil;
        private static Vector3 naturalPreviousPlayer;
        private static Transform naturalLookTarget;
        private static string naturalPhoto, naturalFailure;
        private static int naturalPhotoIndex, naturalObservedFrame = -1, damageFrame;
        private static GameObject damageSource;
        private static float damageAmount;
        private static uint damageRevision;
        private static bool naturalDone;
        private const int ProfileABWarmFrames = 4, ProfileABSampleFrames = 8;
        private static bool profileABActive, profileABLoopInstalled;
        private static float profileABOriginalTimeScale, profileABGameTime;
        private static double profileABDeadline;
        private static LightShadows profileABConfiguredSun;
        private static ProfilerRecorder profileABDraws, profileABPasses;
        private static int profileABLeg = -1, profileABGeneration, profileABWarm, profileABStable;
        private static int profileABCameraFrame = -1, profileABCameraGeneration, profileABCameraCount, profileABMainCount;
        private static int profileABReadFrame = -1, profileABExcludedFrame = -1;
        private static ulong profileABCameraHash;
        private static string profileABPreviousWorld, profileABCameraSignature, profileABSourceJson, profileABTargetJson;
        private static AarisOfflineBRDirector profileABDirector;
        private static readonly List<Material> profileABMaterials = new List<Material>(16);
        private struct ProfileABPublishedFrame { }

        [Serializable] private sealed class Report
        {
            public string status = "RUNNING", reason, unity, graphicsApi, graphicsDevice;
            public string failureCaptureError;
            public List<Photo> failurePhotos = new List<Photo>();
            public string scope = "Actual saved launch and world scenes in native Editor Play Mode; real uGUI event dispatch, production portrait RenderTexture and real GameView camera/UI render. No fixture actor, scene replacement, synthetic image, forced ready flag, flight teleport or handset performance claim.";
            public string timingScope = "Readback, PNG encoding, reflection and explicit extra GameView renders are QA overhead. Elapsed times are diagnostic only; software GPU/Editor results cannot certify Snapdragon/Adreno GLES3 or Vulkan performance.";
            public List<CaseResult> cases = new List<CaseResult>();
        }
        [Serializable] private sealed class CaseResult
        {
            public string name, status = "RUNNING", reason;
            public int previewRendererCount, activeInputSystems, heldFrames, mainCameraRenderedFrames;
            public int preparedAircraftId, boardedAircraftId, startFrame, firstFlightFrame, landedFrame;
            public int selectedColourway, persistedColourwayAtLaunch;
            public bool actualLaunchScene, previewOnlyPresentation, allPreviewRenderersOnPortraitLayer;
            public bool portraitCullingNegativeControl, portraitRendererRestored, portraitRendererAssetUnchanged;
            public int portraitUnprimedNativeFrames;
            public List<string> portraitDiagnostics = new List<string>();
            public int portraitLayer;
            public bool requestedBeforeReady, requestedAfterReady, flightStayedHeld, gameClockContinued;
            public bool realUiHitTestPassed, dragRotatedPreview, threeCachedFinishes, nativePreviewRetiredBeforeReveal;
            public bool wardrobeMatchesFlight, wardrobeMatchesLanding, noGroundCameraExposure;
            public bool naturalFreefall, freefallCaptured, naturalCanopy, naturalLanding, eventSystemSurvivedDeparture;
            public float heldSeconds, firstCameraClearance, firstPlayerClearance;
            public Vector3 firstCameraPosition, firstPlayerPosition;
            public List<Photo> photos = new List<Photo>();
            public List<Transition> transitions = new List<Transition>();
            public List<string> inputDiagnostics = new List<string>();
            public NaturalMatch natural;
            public RenderProfile renderProfile;
            public ProfileComparison profileAB;
            public WorldViewport worldViewport;
            public int naturalNativeCameraFrames;
        }
        [Serializable] private sealed class WorldViewport
        {
            public string scope = "QA-only native GameView pixel count reduced after real ejection; original camera, complete world, production render profile and LOD settings retained. Full-resolution photos still use 1280x720 native renders. No Android performance inference.";
            public bool requested, entered, nativePixelsVerified, restored;
            public Vector2 requestedSize, observedScreenSize, nativeCameraSize, originalTargetSize;
            public Rect originalWindow;
            public int cullingMask, maximumLODLevel, activeRendererCount, activeTerrainCount;
            public float lodBias;
        }
        [Serializable] private sealed class LiveProgress
        {
            public string scope = "Read-only QA progress; timings include software rendering, reflection and file-write overhead.", dropPhase;
            public int stage, frame, screenWidth, screenHeight, nativeCameraEnds, lastNativeFrame, nativeCameraWidth, nativeCameraHeight;
            public double editorWallSeconds, realtimeSeconds, lastNativeEndWallSeconds;
            public float gameTime, unscaledTime, deltaTime, maximumDeltaTime, timeScale, cachedGroundClearance;
            public Vector3 playerPosition;
            public bool playing, paused, loaderPresent, held, capsuleEnabled, mainCameraEnabled, reducedViewport;
        }
        [Serializable] private sealed class ProfileComparison
        {
            public string status = "RUNNING";
            public string scope = "Separate render-only comparison after actual natural landing, before the natural-match clock. Time.timeScale is temporarily zero; both legs use the same actual paused HUD state, which production pause policy may hide. Original pipeline references/world-sun shadows versus the existing production Adreno610 clone. No actor moves, controller overrides, scene replacement, terrain hiding or camera-mask changes. Published complete-frame Draw Calls/SetPass counts include the native Editor/GameView render path; they are not Android driver, handset frame-time, GC or unpaused-HUD totals.";
            public string worldSignature, cameraRenderSignature, error;
            public int rendererCount, activeRenderers, terrainCount, visibleTerrains, canvasCount, visibleCanvases, spawnedRivals;
            public float frozenGameTime, originalTimeScale, drawReductionPercent, setPassReductionPercent;
            public bool comparable, restoredTargetProfile, restoredTimeScale, drawReductionObserved, setPassReductionObserved;
            public ProfileLeg[] legs = new ProfileLeg[2];
        }
        [Serializable] private sealed class ProfileLeg
        {
            public string name, photo;
            public PipelineSnapshot pipeline;
            public string sunShadows;
            public int warmFrames;
            public long drawMin, drawMedian, drawMax, setPassMin, setPassMedian, setPassMax;
            public List<ProfileFrame> frames = new List<ProfileFrame>(ProfileABSampleFrames);
        }
        [Serializable] private sealed class ProfileFrame
        {
            public int completedFrame, readAtFrame, nativeCameraRenders, mainCameraRenders;
            public long drawCalls, setPassCalls;
            public string worldSignature, cameraRenderSignature;
        }
        private struct ProfileWorld
        {
            internal string signature;
            internal int rendererCount, activeRenderers, terrainCount, visibleTerrains, canvasCount, visibleCanvases, spawnedRivals;
        }
        [Serializable] private sealed class RenderProfile
        {
            public string name = "adreno610", sourceAsset, mainLight;
            public string scope = "Explicit target configuration emulation in native Editor/software graphics. Production Adreno 610 settings applied to a temporary pipeline clone after the actual world loads; full map, renderer data, water and textures retained. This is not Android GPU, GLES3/Vulkan driver or handset frame-time evidence.";
            public bool applied, sourceAssetUnchanged, pipelineReferencesRestored, sunRestored;
            public string originalSunShadows, configuredSunShadows;
            public PipelineSnapshot original, configured;
        }
        [Serializable] private sealed class PipelineSnapshot
        {
            public float renderScale, shadowDistance;
            public int msaa, cascades, shadowmapResolution;
            public bool hdr, depthTexture, opaqueTexture;

            internal static PipelineSnapshot Read(UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset asset)
            {
                return new PipelineSnapshot { renderScale = asset.renderScale, shadowDistance = asset.shadowDistance,
                    msaa = asset.msaaSampleCount, cascades = asset.shadowCascadeCount,
                    shadowmapResolution = asset.mainLightShadowmapResolution, hdr = asset.supportsHDR,
                    depthTexture = asset.supportsCameraDepthTexture, opaqueTexture = asset.supportsCameraOpaqueTexture };
            }

            internal bool Matches(UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset asset)
            {
                return asset != null && Mathf.Approximately(renderScale, asset.renderScale) &&
                    Mathf.Approximately(shadowDistance, asset.shadowDistance) && msaa == asset.msaaSampleCount &&
                    cascades == asset.shadowCascadeCount && shadowmapResolution == asset.mainLightShadowmapResolution &&
                    hdr == asset.supportsHDR && depthTexture == asset.supportsCameraDepthTexture &&
                    opaqueTexture == asset.supportsCameraOpaqueTexture;
            }
        }
        [Serializable] private sealed class NaturalMatch
        {
            public string scope = "Actual landed match at 1x; real player locomotion input and look swipes only, including sprint to escape after incoming fire/low health. Production director/bots/spawns/HP untouched. Camera scans and follows observable nearby opponents for review. No healing, injected damage, manual bot ticks or actor relocation. Read-only sampling and PNG overhead invalidate performance inference.";
            public float targetSeconds, observedSeconds, playerMetres, blockedSeconds, maximumPlayerStep, maximumRivalStep;
            public int completedFrames, blockedFrames, evasionFrames, peakSpawned, peakAlive, closeActors, approachedActors, completedPoseSamples;
            public int rivalDamageEvents, ignoredDamageEvents, ignoredZoneEvents, ignoredImpactEvents, unpairedDamageEvents;
            public int spentRoundsAtPlayer, nearFaceSpawns, sourceClassifierChecks;
            public bool damageNegativeControls, originalRosterPreserved = true, playerDied, finished;
            public float rivalDamageAmount, firstVisibleContact = -1f, firstIncomingDamage = -1f, firstObservedShot = -1f;
            public List<NaturalActor> actors = new List<NaturalActor>();
            public List<NaturalCheckpoint> checkpoints = new List<NaturalCheckpoint>();
        }
        [Serializable] private sealed class NaturalActor
        {
            public int slot, instanceId, completedPoseSamples, spentRoundsAtPlayer, sourceDamageEvents;
            public float firstObservedAt, firstDistance, minimumDistance = 99999f, travelMetres, approachMetres;
            public float longestConsecutiveApproach, firstVisibleCloseAt = -1f, lastVisibleCloseAt = -1f;
            public int pressureCheckpointSamples;
            public string firstPressureGunId, lastPressureGunId;
        }
        [Serializable] private sealed class NaturalCheckpoint
        {
            public float seconds, gameTime, health, nearestDistance, matchElapsed;
            public Vector3 playerPosition, cameraPosition;
            public int spawned, alive, closeActors, approachedActors, rivalDamageEvents, spentRoundsAtPlayer;
            public int pacingTicks, strategicOrders, spawnPass, attemptedSlot, activePressureOrders, omittedPressureSnapshots;
            public float nextPacingAt, nextSpawnAt, lastPlayerCombatAt, lastPlayerEncounterAt, pacingTravelSpeed;
            public Vector3 pacingTravelDirection;
            public bool spawnComplete;
            public List<NaturalPressureSnapshot> pressure = new List<NaturalPressureSnapshot>(3);
        }
        [Serializable] private sealed class NaturalPressureSnapshot
        {
            public int slot, instanceId, kind, stage, magazine, reserve;
            public string gunId, gunCategory;
            public float sightRange, fireRange, playerDistance, goalPlayerDistance, routeRemainingMetres;
            public Vector3 actorPosition, playerPosition, goalPosition, actorForward, horizontalVelocity;
            public bool targetIsPlayer, hasTarget, canSee, virtualBody, cameraRelevant, unarmedOrEmpty;
            public float orderExpiresAt, repathDueAt, progressCheckAt, retryAfterAt, nextThinkAt, nextAttackAt;
            public float coverUntil, healingUntil, progressOriginalMetres, progressRemainingMetres;
            public Vector3 progressOrigin, progressGoal;
        }
        private sealed class NaturalProbe
        {
            internal Component actor;
            internal Transform pose, previousTarget;
            internal AarisOfflineHealth health;
            internal object previousGun;
            internal int previousMagazine, previousShotFrame = -1;
            internal Vector3 previousPosition;
            internal float consecutiveApproach, previousAttackDeadline;
            internal NaturalActor record;
        }
        [Serializable] private sealed class Photo
        {
            public string file, source;
            public int frame, width, height, visiblePixels, errorMagentaPixels;
        }
        [Serializable] private sealed class Transition
        {
            public int frame;
            public string phase;
            public bool held, ready, cameraEnabled, coverPresent;
            public float coverAlpha, flightProgress;
        }

        static AarisLobbyPlayQA()
        {
            EditorApplication.update += Tick;
            AssemblyReloadEvents.beforeAssemblyReload += ProfileABBeforeReload;
            AssemblyReloadEvents.beforeAssemblyReload += WorldViewportBeforeReload;
            EditorApplication.playModeStateChanged += WorldViewportPlayModeChanged;
            EditorApplication.playModeStateChanged += ProfileABPlayModeChanged;
            if (SessionState.GetBool(Key, false) && !SessionState.GetBool(Key + ".Ending", false)) AttachHooks();
        }

        private static string Output
        {
            get
            {
                string path = Environment.GetEnvironmentVariable("AARIS_LOBBY_QA_OUT");
                path = Path.GetFullPath(string.IsNullOrEmpty(path) ? "/tmp/aaris-lobby-play-qa" : path);
                if (!path.StartsWith("/tmp/", StringComparison.Ordinal))
                    throw new InvalidOperationException("LOBBY_QA_OUTPUT_MUST_BE_UNDER_TMP");
                return path;
            }
        }
        private static string CaseDirectory => Path.Combine(Output, SessionState.GetInt(Key + ".Case", 0) == 0 ? "late-start" : "early-start");
        private static bool Early => SessionState.GetInt(Key + ".Case", 0) == 1;
        private static bool Ready => loader != null && (bool)typeof(AarisMatchLoading)
            .GetProperty("ReadyToDeploy", InstanceFields).GetValue(loader);
        private static bool Held => (bool)typeof(AarisMatchLoading).GetProperty("HoldsFlight", StaticFields).GetValue(null);
        private static bool ReducedWorldViewRequested => Environment.GetEnvironmentVariable("AARIS_LOBBY_QA_REDUCED_WORLD_VIEW") == "1";

        [MenuItem("Aaris/CI/Capture actual lobby and flight handoff")]
        public static void Run()
        {
            Require(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling,
                "LOBBY_QA_REQUIRES_IDLE_BATCH_EDITOR_WITH_GRAPHICS");
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
                Require(!UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty, "UNSAVED_SCENE");
            Require(SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null, "LOBBY_QA_REQUIRES_NATIVE_GRAPHICS");
            string renderProfile = Environment.GetEnvironmentVariable("AARIS_LOBBY_QA_RENDER_PROFILE");
            Require(string.IsNullOrEmpty(renderProfile) || renderProfile == "adreno610", "UNKNOWN_LOBBY_QA_RENDER_PROFILE");
            Require(!ProfileABRequested || renderProfile == "adreno610", "PROFILE_AB_REQUIRES_EXISTING_ADRENO610_PROFILE_OWNER");
            string reducedView = Environment.GetEnvironmentVariable("AARIS_LOBBY_QA_REDUCED_WORLD_VIEW");
            Require(string.IsNullOrEmpty(reducedView) || reducedView == "1", "UNKNOWN_LOBBY_QA_WORLD_VIEW_MODE");
            Require(File.Exists(AarisMatchLoading.LaunchScenePath), "PRODUCTION_LAUNCH_SCENE_MISSING");
            Require(UnityEngine.SceneManagement.SceneUtility.GetBuildIndexByScenePath(AarisMatchLoading.WorldScenePath) >= 0,
                "PRODUCTION_WORLD_NOT_IN_BUILD_SETTINGS");
            Directory.CreateDirectory(Output);
            SessionState.SetBool(Key + ".HadPreference", PlayerPrefs.HasKey(Preference));
            SessionState.SetInt(Key + ".OriginalPreference", PlayerPrefs.GetInt(Preference, 0));
            SessionState.SetBool(Key + ".AsyncShaders", ShaderUtil.allowAsyncCompilation);
            SessionState.SetBool(Key, true);
            SessionState.SetBool(Key + ".Ending", false);
            SessionState.SetBool(Key + ".NextCase", false);
            SessionState.SetInt(Key + ".Case", 0);
            SessionState.SetInt(Key + ".Exit", 1);
            SessionState.SetFloat(Key + ".Deadline", (float)EditorApplication.timeSinceStartup + 1200f);
            report = new Report { unity = Application.unityVersion,
                graphicsApi = SystemInfo.graphicsDeviceType.ToString(), graphicsDevice = SystemInfo.graphicsDeviceName };
            File.WriteAllText(Path.Combine(Output, "report.json"), JsonUtility.ToJson(report, true));
            BeginSession();
        }

        private static void BeginSession()
        {
            // No scene asset is saved or replaced. Both cases start through
            // the same first scene included in the Android build.
            ResetCase();
            AttachHooks();
            ShaderUtil.allowAsyncCompilation = false;
            EnsureGameView();
            EditorSceneManager.OpenScene(AarisMatchLoading.LaunchScenePath, OpenSceneMode.Single);
            EditorApplication.isPlaying = true;
        }

        private static void ResetCase()
        {
            loader = null; drop = null; player = null; preview = null; previewRoot = null;
            portraitCamera = matchCamera = null; lobby = null; cover = null;
            stage = 0; lastFrame = -1; stageFrame = portraitRenderedFrame = -1;
            gameViewRenderedFrame = -1;
            mainCameraEndCallbacks = 0;
            lastMainCameraEndFrame = lastNaturalCameraEndFrame = lastContinuousSubmission = -1;
            lastMainCameraWidth = lastMainCameraHeight = 0;
            lastMainCameraEndWall = nextLiveProgress = 0d;
            lastLiveStage = -1; lastLiveDropPhase = null;
            lastPortraitRenderer = null; portraitRendererAsset = null; portraitRendererSnapshot = null;
            preparedAircraftId = 0; outfitIndex = 0; readyFrame = -1;
            readyAt = lastPump = 0d; pendingFailure = null; ending = initialised = false;
            sample = null;
            Array.Clear(observedFinishes, 0, observedFinishes.Length);
        }

        private static void AttachHooks()
        {
            if (hooksAttached) return;
            hooksAttached = true;
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += SceneLoaded;
            RenderPipelineManager.beginCameraRendering += BeforeCamera;
            RenderPipelineManager.endCameraRendering += AfterCamera;
            Application.logMessageReceived += LogReceived;
        }

        private static void DetachHooks()
        {
            if (!hooksAttached) return;
            hooksAttached = false;
            UnityEngine.SceneManagement.SceneManager.sceneLoaded -= SceneLoaded;
            RenderPipelineManager.beginCameraRendering -= BeforeCamera;
            RenderPipelineManager.endCameraRendering -= AfterCamera;
            Application.logMessageReceived -= LogReceived;
        }

        private static void SceneLoaded(UnityEngine.SceneManagement.Scene scene, UnityEngine.SceneManagement.LoadSceneMode mode)
        {
            if (!SessionState.GetBool(Key, false) || !EditorApplication.isPlaying || ending) return;
            try
            {
                if (scene.path == AarisMatchLoading.LaunchScenePath) InitialiseCase();
                if (scene.path == AarisMatchLoading.WorldScenePath && loader != null)
                {
                    GameObject prepared = Get<GameObject>(loader, "preparedAircraft");
                    if (prepared != null) preparedAircraftId = prepared.GetInstanceID();
                    ApplyQaRenderProfile();
                }
            }
            catch (Exception error) { pendingFailure = error.ToString(); }
        }

        private static void ApplyQaRenderProfile()
        {
            if (Environment.GetEnvironmentVariable("AARIS_LOBBY_QA_RENDER_PROFILE") != "adreno610") return;
            Require(!pipelineReferencesCaptured && qaPipeline == null && sample != null,
                "QA_RENDER_PROFILE_APPLIED_MORE_THAN_ONCE");
            sourcePipeline = GraphicsSettings.currentRenderPipeline as UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset;
            Require(sourcePipeline != null, "QA_RENDER_PROFILE_REQUIRES_ACTIVE_URP");
            sample.renderProfile = new RenderProfile { sourceAsset = AssetDatabase.GetAssetPath(sourcePipeline),
                original = PipelineSnapshot.Read(sourcePipeline) };
            originalQualityPipeline = QualitySettings.renderPipeline;
            originalDefaultPipeline = GraphicsSettings.defaultRenderPipeline;
            pipelineReferencesCaptured = true;
            qaPipeline = Object.Instantiate(sourcePipeline);
            qaPipeline.name = "Lobby QA temporary Adreno 610 profile";
            qaPipeline.hideFlags = HideFlags.DontSave;
            Type profile = typeof(AarisMatchLoading).Assembly.GetType("Aaris.MapReview.AarisAdreno610RenderSettings", true);
            ConstructorInfo constructor = profile.GetConstructor(InstanceFields, null,
                new[] { typeof(UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset) }, null);
            restoreRenderProfile = profile.GetMethod("Restore", InstanceFields);
            Require(constructor != null && restoreRenderProfile != null, "PRODUCTION_ADRENO_PROFILE_API_MISSING");
            // This is the actual world sun, before its first camera render.
            // Exclude the isolated portrait key only during light selection so
            // an unassigned RenderSettings.sun cannot select a lobby-only light.
            Light portraitKey = Get<Light>(loader, "previewLight");
            bool keyEnabled = portraitKey != null && portraitKey.enabled;
            try
            {
                if (portraitKey != null) portraitKey.enabled = false;
                qaRenderProfile = constructor.Invoke(new object[] { qaPipeline });
            }
            finally { if (portraitKey != null) portraitKey.enabled = keyEnabled; }
            Require((bool)profile.GetProperty("Applied", InstanceFields).GetValue(qaRenderProfile),
                "PRODUCTION_ADRENO_PROFILE_DID_NOT_APPLY");
            profileSun = Get<Light>(qaRenderProfile, "mainLight");
            originalSunShadows = Get<LightShadows>(qaRenderProfile, "originalLightShadows");
            Require(profileSun != null && profileSun.gameObject.scene.path == AarisMatchLoading.WorldScenePath,
                "QA_RENDER_PROFILE_DID_NOT_SELECT_REAL_WORLD_SUN");
            QualitySettings.renderPipeline = qaPipeline;
            GraphicsSettings.defaultRenderPipeline = qaPipeline;
            RenderProfile record = sample.renderProfile;
            record.applied = true;
            record.mainLight = profileSun.name;
            record.originalSunShadows = originalSunShadows.ToString();
            record.configuredSunShadows = profileSun.shadows.ToString();
            record.configured = PipelineSnapshot.Read(qaPipeline);
            record.sourceAssetUnchanged = record.original.Matches(sourcePipeline);
            Require(record.sourceAssetUnchanged && record.configured.depthTexture == record.original.depthTexture &&
                record.configured.opaqueTexture == record.original.opaqueTexture,
                "QA_RENDER_PROFILE_MUTATED_SOURCE_OR_WATER_TEXTURE_POLICY");
            WriteProgress();
        }

        private static string RestoreQaRenderProfile()
        {
            if (!pipelineReferencesCaptured && qaPipeline == null) return null;
            var failures = new List<string>();
            try { if (qaRenderProfile != null) restoreRenderProfile.Invoke(qaRenderProfile, null); }
            catch (Exception error) { failures.Add("profile: " + error.Message); }
            // Restore both original references independently even if one
            // restoration throws. Nothing is saved to an asset or scene.
            if (pipelineReferencesCaptured)
            {
                try { QualitySettings.renderPipeline = originalQualityPipeline; }
                catch (Exception error) { failures.Add("quality reference: " + error.Message); }
                try { GraphicsSettings.defaultRenderPipeline = originalDefaultPipeline; }
                catch (Exception error) { failures.Add("default reference: " + error.Message); }
            }
            RenderProfile record = sample != null ? sample.renderProfile : null;
            if (record != null)
            {
                record.sourceAssetUnchanged = record.original.Matches(sourcePipeline);
                record.pipelineReferencesRestored = QualitySettings.renderPipeline == originalQualityPipeline &&
                    GraphicsSettings.defaultRenderPipeline == originalDefaultPipeline;
                record.sunRestored = profileSun == null || profileSun.shadows == originalSunShadows;
                if (!record.sourceAssetUnchanged || !record.pipelineReferencesRestored || !record.sunRestored)
                    failures.Add("source asset, pipeline references or world sun did not restore");
            }
            try { if (qaPipeline != null) Object.DestroyImmediate(qaPipeline); }
            catch (Exception error) { failures.Add("temporary pipeline: " + error.Message); }
            qaPipeline = sourcePipeline = null;
            originalQualityPipeline = originalDefaultPipeline = null;
            qaRenderProfile = null; restoreRenderProfile = null; profileSun = null;
            pipelineReferencesCaptured = false;
            return failures.Count == 0 ? null : "QA_RENDER_PROFILE_RESTORE_FAILED: " + string.Join("; ", failures);
        }

        private static void InitialiseCase()
        {
            if (initialised) return;
            Require(UnityEngine.SceneManagement.SceneManager.GetActiveScene().path == AarisMatchLoading.LaunchScenePath,
                "QA_MISSED_PRODUCTION_LAUNCH_SCENE");
            loader = Object.FindFirstObjectByType<AarisMatchLoading>();
            Require(loader != null, "PRODUCTION_LOBBY_NOT_CREATED");
            report = JsonUtility.FromJson<Report>(File.ReadAllText(Path.Combine(Output, "report.json")));
            sample = new CaseResult { name = Early ? "start-before-ready" : "start-after-ready",
                actualLaunchScene = true, persistedColourwayAtLaunch = PlayerPrefs.GetInt(Preference, 0) };
            report.cases.Add(sample);
            Directory.CreateDirectory(CaseDirectory);
            lobby = Get<Component>(loader, "lobby");
            preview = Get<AarisCharacterVisual>(loader, "previewVisual");
            previewRoot = Get<GameObject>(loader, "previewRoot");
            portraitCamera = Get<Camera>(loader, "previewCamera");
            CapturePortraitRendererState();
            cover = lobby.GetComponent<CanvasGroup>();
            Require(cover != null && cover.alpha == 1f && cover.blocksRaycasts && Held, "LOBBY_MUST_OWN_INITIAL_PRESENTATION");
            Require(previewRoot != null && previewRoot.GetComponent<AarisThirdPersonPlayer>() == null &&
                previewRoot.GetComponent<AarisOfflineDrop>() == null &&
                previewRoot.GetComponent<CharacterController>() != null &&
                !previewRoot.GetComponent<CharacterController>().enabled, "PREVIEW_MUST_NOT_SPAWN_GAMEPLAY");
            sample.previewOnlyPresentation = true;
            initialised = true;
            EnsureGameView();
            // sceneLoaded precedes Start and the first native canvas batch.
            // GraphicRaycaster excludes graphics with native depth -1, even
            // when their RectTransforms already have plausible dimensions.
            // Preserve the launch observation here; interact after a rendered
            // GameView and subsequent normal canvas/layout frame in Advance.
            stage = 0;
            stageFrame = Time.frameCount;
            RecordTransition("launch");
            WriteProgress();
        }

        private static void Tick()
        {
            if (!SessionState.GetBool(Key, false)) return;
            if (SessionState.GetBool(Key + ".Ending", false))
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                RestorePreferencesAndEditor();
                SessionState.SetBool(Key, false);
                EditorApplication.Exit(SessionState.GetInt(Key + ".Exit", 1));
                return;
            }
            if (SessionState.GetBool(Key + ".NextCase", false))
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetBool(Key + ".NextCase", false);
                SessionState.SetInt(Key + ".Case", 1);
                BeginSession();
                return;
            }
            try
            {
                WriteLiveProgress(false);
                Require(EditorApplication.timeSinceStartup < SessionState.GetFloat(Key + ".Deadline", 0f), "LOBBY_PLAY_QA_TIMEOUT");
                if (!EditorApplication.isPlaying || EditorApplication.isPaused) return;
                if (!initialised) InitialiseCase();
                Require(string.IsNullOrEmpty(pendingFailure), pendingFailure);
                if (Time.frameCount == lastFrame) return;
                lastFrame = Time.frameCount;
                if (loader != null)
                {
                    Require(!Get<bool>(loader, "failed"), "PRODUCTION_LOBBY_REPORTED_FAILURE: " + Get<string>(loader, "failureMessage"));
                    GameObject prepared = Get<GameObject>(loader, "preparedAircraft");
                    if (prepared != null) preparedAircraftId = prepared.GetInstanceID();
                    if (drop == null) drop = Get<AarisOfflineDrop>(loader, "flight");
                    if (matchCamera == null) matchCamera = Get<Camera>(loader, "matchCamera");
                }
                if (drop != null && player == null) player = drop.GetComponent<AarisThirdPersonPlayer>();
                ObservePresentation();
                // Batch mode does not resume WaitForEndOfFrame. The Editor's
                // actual GameView render entry also submits the production
                // portrait camera and screen-space overlay canvas normally.
                if (!profileABActive && loader != null && EditorApplication.timeSinceStartup - lastPump > .30d)
                { RenderActualGameView(); lastPump = EditorApplication.timeSinceStartup; }
                // An enabled camera alone is not evidence that batch-mode
                // native culling evaluated visible rigs. Submit the same
                // camera once if this frame has not completed a real render.
                if (loader == null && matchCamera != null && matchCamera.enabled && !profileABActive)
                    PumpContinuousWorldView();
                Advance();
                WriteLiveProgress(false);
            }
            catch (Exception error) { Finish(false, error.ToString()); }
        }

        private static void Advance()
        {
            if (stage == 0)
            {
                if (gameViewRenderedFrame < stageFrame || Time.frameCount - stageFrame < 2) return;
                if (Early)
                {
                    Require(sample.persistedColourwayAtLaunch == 2, "WARDROBE_CHOICE_DID_NOT_SURVIVE_PLAY_SESSION_RESTART");
                    Require(!Ready, "EARLY_START_DID_NOT_PRECEDE_WORLD_READINESS");
                    Click("Outfit 1");
                    sample.selectedColourway = 1;
                    PressStart();
                    sample.requestedBeforeReady = true;
                    stage = 5;
                }
                else { Click("Outfit 0"); stage = 1; }
                stageFrame = Time.frameCount;
                WriteProgress();
            }
            else if (stage == 1)
            {
                if (!preview.HasWorkingHumanoid || portraitRenderedFrame < stageFrame ||
                    Time.frameCount - stageFrame < 3) return;
                ValidatePreview();
                var outfit = previewRoot.GetComponentInChildren<AarisVanguardCoat>(true);
                Require(outfit != null, "REAL_PREVIEW_WARDROBE_MISSING");
                observedFinishes[outfitIndex] = outfit.GetComponent<SkinnedMeshRenderer>().sharedMaterial;
                Require(observedFinishes[outfitIndex] != null, "PREVIEW_FINISH_MISSING");
                string[] names = { "midnight", "dune", "frost" };
                CapturePortrait("portrait-" + names[outfitIndex]);
                CaptureGameView("menu-" + names[outfitIndex], true);
                if (++outfitIndex < 3)
                {
                    Click("Outfit " + outfitIndex);
                    stageFrame = Time.frameCount + 1;
                    return;
                }
                Require(observedFinishes[0] != observedFinishes[1] && observedFinishes[1] != observedFinishes[2] &&
                    observedFinishes[0] != observedFinishes[2], "THREE_WARDROBE_FINISHES_MUST_BE_DISTINCT");
                for (int i = 0; i < 3; i++)
                {
                    Click("Outfit " + i);
                    Require(outfit.GetComponent<SkinnedMeshRenderer>().sharedMaterial == observedFinishes[i], "WARDROBE_SWITCH_MUST_REUSE_CACHED_FINISH");
                }
                sample.threeCachedFinishes = true;
                sample.selectedColourway = 2;
                portraitRotation = previewRoot.transform.rotation;
                var avatar = lobby.transform.Find("Safe area/Portrait region/Character preview");
                var pointer = new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current)
                    { delta = new Vector2(100f, 0f) };
                Require(UnityEngine.EventSystems.ExecuteEvents.Execute(avatar.gameObject, pointer,
                    UnityEngine.EventSystems.ExecuteEvents.dragHandler), "REAL_PORTRAIT_DRAG_HANDLER_MISSING");
                Require(Quaternion.Angle(portraitRotation, previewRoot.transform.rotation) > 5f, "PORTRAIT_DRAG_DID_NOT_ROTATE_ACTUAL_RIG");
                sample.dragRotatedPreview = true;
                stageFrame = Time.frameCount + 1;
                stage = 2;
            }
            else if (stage == 2)
            {
                if (portraitRenderedFrame < stageFrame || Time.frameCount - stageFrame < 3) return;
                CapturePortrait("portrait-three-quarter");
                CaptureGameView("menu-three-quarter", true);
                // Render the same production camera with no geometry for a
                // negative control, then restore it before Start. A background
                // gradient, stale image or menu decoration cannot pass as a rig.
                portraitCamera.cullingMask = 0;
                stageFrame = Time.frameCount + 1;
                stage = 20;
            }
            else if (stage == 20)
            {
                if (portraitRenderedFrame < stageFrame) return;
                ReadPhoto(Get<RenderTexture>(loader, "previewTexture"), "portrait-excluded-control",
                    "production-portrait-camera-native-zero-culling-mask-control", true, false, true);
                portraitCamera.cullingMask = 1 << previewRoot.layer;
                stageFrame = Time.frameCount + 1;
                stage = 21;
            }
            else if (stage == 21)
            {
                if (portraitRenderedFrame < stageFrame) return;
                ValidatePreview();
                CapturePortrait("portrait-restored-control");
                sample.portraitCullingNegativeControl = true;
                stage = 3;
            }
            else if (stage == 3)
            {
                if (!Ready) return;
                Require(drop != null && matchCamera != null && Held, "READY_WITHOUT_HELD_REAL_FLIGHT");
                heldProgress = Get<float>(drop, "flightProgress");
                heldGameTime = Time.time;
                readyAt = Time.realtimeSinceStartupAsDouble;
                readyFrame = Time.frameCount;
                ValidateBoardedAircraft();
                drop.OnAction();
                Require(drop.Phase == AarisOfflineDrop.DropPhase.InPlane, "EJECT_ESCAPED_OPAQUE_LOBBY");
                stage = 4;
                RecordTransition("ready-held");
            }
            else if (stage == 4)
            {
                Require(Held && drop.Phase == AarisOfflineDrop.DropPhase.InPlane &&
                    Mathf.Abs(Get<float>(drop, "flightProgress") - heldProgress) < .000001f,
                    "FLIGHT_ADVANCED_WHILE_WAITING_FOR_START");
                sample.heldFrames++;
                if (Time.frameCount - readyFrame < 30 || Time.realtimeSinceStartupAsDouble - readyAt < 1d) return;
                sample.heldSeconds = (float)(Time.realtimeSinceStartupAsDouble - readyAt);
                sample.flightStayedHeld = true;
                sample.gameClockContinued = Time.time > heldGameTime + .1f;
                Require(sample.gameClockContinued, "LOBBY_MUST_NOT_PAUSE_WORLD_PREPARATION_WITH_TIME_SCALE");
                Require(PlayerPrefs.GetInt(Preference, -1) == 2, "SELECTED_WARDROBE_NOT_PERSISTED");
                ValidateMatchWardrobe();
                CaptureGameView("menu-ready-held", true);
                PressStart();
                sample.requestedAfterReady = true;
                stage = 5;
            }
            else if (stage == 5)
            {
                if (Early && loader != null && sample.photos.Count == 0 && Held)
                    CaptureGameView("menu-early-request", true);
                if (loader != null || sample.firstFlightFrame == 0) return;
                Require(drop != null && drop.Phase == AarisOfflineDrop.DropPhase.InPlane && matchCamera.enabled,
                    "DEPARTURE_DID_NOT_REVEAL_REAL_AIRCRAFT");
                Require(Get<float>(drop, "flightProgress") > 0f, "FLIGHT_DID_NOT_START_AFTER_RELEASE");
                ValidateMatchWardrobe();
                sample.wardrobeMatchesFlight = true;
                sample.activeInputSystems = CountActiveInputSystems();
                Require(sample.activeInputSystems == 1 && UnityEngine.EventSystems.EventSystem.current != null,
                    "DEPARTURE_MUST_RETAIN_EXACTLY_ONE_INPUT_SYSTEM");
                sample.eventSystemSurvivedDeparture = true;
                CaptureGameView("flight", false);
                RecordTransition("flight-revealed");
                if (Early) { CompleteCase(); return; }
                drop.OnAction();
                Require(drop.IsFreefall, "REAL_EJECT_ACTION_DID_NOT_ENTER_FREEFALL");
                sample.naturalFreefall = true;
                descentBegan = Time.time;
                if (ReducedWorldViewRequested) EnterReducedWorldViewport();
                stage = 6;
                stageFrame = Time.frameCount;
            }
            else if (stage == 6)
            {
                ValidateMatchWardrobe();
                Require(Time.time - descentBegan < 100f, "NATURAL_DROP_DID_NOT_LAND");
                if (drop.IsUnderCanopy) sample.naturalCanopy = true;
                // Editor callbacks may skip individual frame counts. Capture
                // once after the minimum delay, while the real drop is still
                // in freefall; never silently omit or relabel that evidence.
                if (!sample.freefallCaptured && Time.frameCount - stageFrame >= 3)
                {
                    Require(drop.IsFreefall, "FREEFALL_CAPTURE_WINDOW_MISSED");
                    CaptureGameView("freefall", false);
                    sample.freefallCaptured = true;
                    RecordTransition("freefall");
                }
                if (!drop.HasLanded) return;
                Require(sample.naturalCanopy && player.enabled && player.GetComponent<CharacterController>().enabled,
                    "LANDING_MUST_RESTORE_REAL_FOOT_CONTROLLER");
                sample.naturalLanding = true;
                sample.landedFrame = Time.frameCount;
                sample.wardrobeMatchesLanding = true;
                stage = 7;
                stageFrame = Time.frameCount;
                RecordTransition("landed");
            }
            else if (stage == 7 && Time.frameCount - stageFrame >= 3)
            {
                CaptureGameView("landed", false);
                if (ProfileABRequested) BeginProfileAB();
                else if (Environment.GetEnvironmentVariable("AARIS_LOBBY_NATURAL_MATCH") == "1") BeginNaturalMatch();
                else CompleteCase();
            }
            else if (stage == 9) AdvanceProfileAB();
            else if (stage == 8)
            {
                if (naturalPhoto != null)
                {
                    string photo = naturalPhoto; naturalPhoto = null;
                    CaptureGameView(photo, false);
                }
                if (!naturalDone) return;
                WriteProgress();
                Require(string.IsNullOrEmpty(naturalFailure), naturalFailure);
                NaturalMatch observed = sample.natural;
                Require(sample.naturalNativeCameraFrames >= Mathf.Max(20, observed.completedFrames - 2),
                    "NATURAL_MATCH_MISSING_DISTINCT_NATIVE_CAMERA_FRAMES: native=" + sample.naturalNativeCameraFrames +
                    " observed=" + observed.completedFrames);
                Require(observed.observedSeconds >= observed.targetSeconds && observed.playerMetres >= 50f,
                    "NATURAL_MATCH_ROUTE_OR_DURATION_INCOMPLETE");
                Require(observed.peakSpawned == 100 && Get<bool>(naturalDirector, "spawnComplete"),
                    "PRODUCTION_MATCH_DID_NOT_POPULATE_100_ORIGINAL_RIVALS");
                Require(observed.originalRosterPreserved && observed.nearFaceSpawns == 0,
                    "NATURAL_MATCH_REPLACED_OR_FACE_SPAWNED_RIVALS");
                Require(observed.closeActors >= 2 && observed.approachedActors >= 2 && observed.completedPoseSamples >= 10,
                    "NATURAL_MATCH_DID_NOT_DELIVER_TWO_VISIBLE_APPROACHING_RIVALS");
                Require(observed.damageNegativeControls && observed.sourceClassifierChecks > 0 &&
                    (observed.rivalDamageEvents > 0 || observed.spentRoundsAtPlayer >= 3),
                    "NO_SOURCE_QUALIFIED_NATURAL_COMBAT_AGAINST_PLAYER");
                Require(observed.blockedSeconds < observed.observedSeconds * .35f,
                    "NATURAL_PLAYER_ROUTE_SPENT_TOO_LONG_BLOCKED");
                observed.finished = true;
                CompleteCase();
            }
        }

        private static bool ProfileABRequested => Environment.GetEnvironmentVariable("AARIS_LOBBY_QA_PROFILE_AB") == "1";

        private static void BeginProfileAB()
        {
            Require(!profileABActive && !Early && drop != null && drop.HasLanded && sample.natural == null &&
                Mathf.Approximately(Time.timeScale, 1f), "PROFILE_AB_MUST_PRECEDE_UNPAUSED_NATURAL_MATCH");
            Require(pipelineReferencesCaptured && qaPipeline != null && qaRenderProfile != null && profileSun != null &&
                QualitySettings.renderPipeline == qaPipeline && GraphicsSettings.defaultRenderPipeline == qaPipeline &&
                sample.renderProfile.original.Matches(sourcePipeline) && sample.renderProfile.configured.Matches(qaPipeline),
                "PROFILE_AB_REQUIRES_INTACT_EXISTING_PROFILE_OWNERSHIP");
            profileABDirector = Object.FindFirstObjectByType<AarisOfflineBRDirector>();
            Require(profileABDirector != null && profileABDirector.isActiveAndEnabled && matchCamera != null && matchCamera.enabled,
                "PROFILE_AB_REQUIRES_ACTUAL_LANDED_MATCH_AND_CAMERA");
            profileABOriginalTimeScale = Time.timeScale;
            profileABGameTime = Time.time;
            profileABConfiguredSun = profileSun.shadows;
            profileABSourceJson = EditorJsonUtility.ToJson(sourcePipeline);
            profileABTargetJson = EditorJsonUtility.ToJson(qaPipeline);
            sample.profileAB = new ProfileComparison { frozenGameTime = profileABGameTime, originalTimeScale = profileABOriginalTimeScale };
            profileABActive = true;
            Time.timeScale = 0f;
            stage = 9;
            profileABLeg = -1; profileABGeneration = profileABWarm = profileABStable = 0;
            profileABCameraFrame = profileABReadFrame = profileABExcludedFrame = -1;
            profileABPreviousWorld = profileABCameraSignature = null;
            profileABDeadline = EditorApplication.timeSinceStartup + 300d;
            profileABDraws = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count", 1);
            profileABPasses = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count", 1);
            Require(profileABDraws.Valid && profileABPasses.Valid &&
                profileABDraws.UnitType == ProfilerMarkerDataUnit.Count && profileABPasses.UnitType == ProfilerMarkerDataUnit.Count,
                "PROFILE_AB_REQUIRES_NATIVE_COUNT_UNITS");
            PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
            Require(EditProfileABLoop(ref loop, true) == 1, "PROFILE_AB_EARLY_UPDATE_HOOK_REQUIRED");
            PlayerLoop.SetPlayerLoop(loop); profileABLoopInstalled = true;
            RecordTransition("profile-ab-render-only-pause");
            WriteProgress();
        }

        private static int EditProfileABLoop(ref PlayerLoopSystem group, bool install)
        {
            PlayerLoopSystem[] old = group.subSystemList;
            if (old == null) return 0;
            int found = 0;
            if (group.type == typeof(EarlyUpdate))
            {
                var next = new List<PlayerLoopSystem>(old.Length + 1);
                if (install) next.Add(new PlayerLoopSystem { type = typeof(ProfileABPublishedFrame), updateDelegate = ReadProfileABFrame });
                for (int i = 0; i < old.Length; i++) if (old[i].type != typeof(ProfileABPublishedFrame)) next.Add(old[i]);
                group.subSystemList = next.ToArray();
                return 1;
            }
            for (int i = 0; i < old.Length; i++) found += EditProfileABLoop(ref old[i], install);
            return found;
        }

        private static void RecordProfileABCamera(Camera camera)
        {
            if (profileABCameraFrame != Time.frameCount)
            {
                profileABCameraFrame = Time.frameCount; profileABCameraGeneration = profileABGeneration;
                profileABCameraCount = profileABMainCount = 0; profileABCameraHash = 1469598103934665603UL;
            }
            if (profileABCameraGeneration != profileABGeneration) profileABCameraGeneration = -1;
            profileABCameraCount++;
            if (camera == matchCamera) profileABMainCount++;
            HashProfileAB(ref profileABCameraHash, camera.GetInstanceID());
            HashProfileAB(ref profileABCameraHash, (int)camera.cameraType);
        }

        private static void ReadProfileABFrame()
        {
            if (!profileABActive || ending || !string.IsNullOrEmpty(pendingFailure)) return;
            int completed = Time.frameCount - 1;
            if (profileABReadFrame == completed) return;
            profileABReadFrame = completed;
            // LastValue is read only after the frame has ended and published.
            // Never count a screenshot render, mixed profile transition, stale
            // camera callback, missing counter, or a zero/headless frame.
            if (profileABCameraFrame != completed || profileABCameraGeneration != profileABGeneration ||
                profileABExcludedFrame == completed || profileABMainCount == 0) return;
            try
            {
                Require(Time.timeScale == 0f && Mathf.Abs(Time.time - profileABGameTime) < .0001f,
                    "PROFILE_AB_SIMULATION_CLOCK_MOVED");
                Require(profileABDraws.Valid && profileABPasses.Valid && profileABDraws.IsRunning && profileABPasses.IsRunning &&
                    profileABDraws.Count > 0 && profileABPasses.Count > 0 &&
                    profileABDraws.LastValue > 0 && profileABPasses.LastValue > 0, "PROFILE_AB_NONZERO_PUBLISHED_COUNTERS_REQUIRED");
                ProfileWorld world = ReadProfileABWorld();
                string cameras = profileABCameraCount + ":" + profileABMainCount + ":" + profileABCameraHash.ToString("X16");
                if (profileABLeg < 0)
                {
                    if (ShaderUtil.anythingCompiling) { profileABStable = 0; return; }
                    profileABStable = world.signature == profileABPreviousWorld && cameras == profileABCameraSignature
                        ? profileABStable + 1 : 1;
                    profileABPreviousWorld = world.signature; profileABCameraSignature = cameras;
                    if (profileABStable >= ProfileABWarmFrames)
                    {
                        ProfileComparison record = sample.profileAB;
                        record.worldSignature = world.signature; record.cameraRenderSignature = cameras;
                        record.rendererCount = world.rendererCount; record.activeRenderers = world.activeRenderers;
                        record.terrainCount = world.terrainCount; record.visibleTerrains = world.visibleTerrains;
                        record.canvasCount = world.canvasCount; record.visibleCanvases = world.visibleCanvases;
                        record.spawnedRivals = world.spawnedRivals;
                    }
                    return;
                }
                Require(world.signature == sample.profileAB.worldSignature,
                    "PROFILE_AB_WORLD_CAMERA_ROSTER_GEOMETRY_OR_PAUSED_HUD_CHANGED");
                bool original = profileABLeg == 0;
                Require(GraphicsSettings.currentRenderPipeline == (original ? sourcePipeline : qaPipeline) &&
                    profileSun.shadows == (original ? originalSunShadows : profileABConfiguredSun),
                    "PROFILE_AB_PIPELINE_OR_SUN_OWNERSHIP_CHANGED");
                ProfileLeg leg = sample.profileAB.legs[profileABLeg];
                if (cameras != sample.profileAB.cameraRenderSignature || ShaderUtil.anythingCompiling)
                {
                    Require(leg.frames.Count == 0, "PROFILE_AB_CAMERA_RENDER_SET_OR_SHADER_READINESS_CHANGED_DURING_MEASUREMENT");
                    profileABWarm = leg.warmFrames = 0;
                    return;
                }
                if (++profileABWarm <= ProfileABWarmFrames) { leg.warmFrames++; return; }
                if (leg.frames.Count >= ProfileABSampleFrames) return;
                leg.frames.Add(new ProfileFrame { completedFrame = completed, readAtFrame = Time.frameCount,
                    nativeCameraRenders = profileABCameraCount, mainCameraRenders = profileABMainCount,
                    drawCalls = profileABDraws.LastValue, setPassCalls = profileABPasses.LastValue,
                    worldSignature = world.signature, cameraRenderSignature = cameras });
            }
            catch (Exception error)
            { sample.profileAB.status = "INVALID"; sample.profileAB.error = error.Message; pendingFailure = error.ToString(); }
        }

        private static void SetProfileABLeg(int index)
        {
            Require(sample.renderProfile.original.Matches(sourcePipeline) && sample.renderProfile.configured.Matches(qaPipeline),
                "PROFILE_AB_SETTINGS_CHANGED_OUTSIDE_OWNERSHIP");
            profileABExcludedFrame = Time.frameCount;
            profileABGeneration++; profileABLeg = index; profileABWarm = 0;
            // The existing QA profile keeps ownership of its untouched clone.
            // Do not Restore/dispose it midway, instantiate another pipeline,
            // alter renderer masks, or rewrite any saved source asset.
            QualitySettings.renderPipeline = index == 0 ? originalQualityPipeline : qaPipeline;
            GraphicsSettings.defaultRenderPipeline = index == 0 ? originalDefaultPipeline : qaPipeline;
            profileSun.shadows = index == 0 ? originalSunShadows : profileABConfiguredSun;
            sample.profileAB.legs[index] = new ProfileLeg { name = index == 0 ? "original-paused" : "adreno610-paused",
                pipeline = PipelineSnapshot.Read(index == 0 ? sourcePipeline : qaPipeline), sunShadows = profileSun.shadows.ToString() };
            WriteProgress();
        }

        private static void AdvanceProfileAB()
        {
            Require(profileABActive && EditorApplication.timeSinceStartup < profileABDeadline, "PROFILE_AB_RENDER_ONLY_TIMEOUT");
            ShaderUtil.allowAsyncCompilation = false;
            gameView.Repaint();
            if (profileABLeg < 0)
            {
                if (profileABStable < ProfileABWarmFrames) return;
                Require(sample.profileAB.activeRenderers > 0 && sample.profileAB.visibleTerrains > 0,
                    "PROFILE_AB_MUST_RETAIN_REAL_WORLD_RENDERERS_AND_TERRAIN");
                SetProfileABLeg(0); return;
            }
            ProfileLeg leg = sample.profileAB.legs[profileABLeg];
            if (leg.frames.Count < ProfileABSampleFrames) return;
            Require(ReadProfileABWorld().signature == sample.profileAB.worldSignature, "PROFILE_AB_SIGNATURE_CHANGED_BEFORE_PHOTO");
            string photo = "profile-ab-" + leg.name;
            CaptureGameView(photo, false); // Extra render/PNG is outside all accepted counter frames.
            Require(ReadProfileABWorld().signature == sample.profileAB.worldSignature, "PROFILE_AB_SIGNATURE_CHANGED_DURING_PHOTO");
            leg.photo = Path.GetFileName(CaseDirectory) + "/" + photo + ".png";
            var draws = new long[leg.frames.Count]; var passes = new long[leg.frames.Count];
            for (int i = 0; i < draws.Length; i++) { draws[i] = leg.frames[i].drawCalls; passes[i] = leg.frames[i].setPassCalls; }
            Array.Sort(draws); Array.Sort(passes);
            leg.drawMin = draws[0]; leg.drawMedian = draws[draws.Length / 2]; leg.drawMax = draws[draws.Length - 1];
            leg.setPassMin = passes[0]; leg.setPassMedian = passes[passes.Length / 2]; leg.setPassMax = passes[passes.Length - 1];
            if (profileABLeg == 0) { SetProfileABLeg(1); return; }
            ProfileComparison result = sample.profileAB;
            Require(EditorJsonUtility.ToJson(sourcePipeline) == profileABSourceJson &&
                EditorJsonUtility.ToJson(qaPipeline) == profileABTargetJson, "PROFILE_AB_PIPELINE_ASSET_OR_CLONE_SETTINGS_MUTATED");
            result.drawReductionPercent = 100f * (result.legs[0].drawMedian - result.legs[1].drawMedian) / result.legs[0].drawMedian;
            result.setPassReductionPercent = 100f * (result.legs[0].setPassMedian - result.legs[1].setPassMedian) / result.legs[0].setPassMedian;
            result.drawReductionObserved = result.legs[1].drawMedian < result.legs[0].drawMedian;
            result.setPassReductionObserved = result.legs[1].setPassMedian < result.legs[0].setPassMedian;
            result.comparable = true;
            string restoreFailure = RestoreProfileAB();
            Require(string.IsNullOrEmpty(restoreFailure), restoreFailure);
            result.status = "PASS_MEASUREMENT"; // An increase is valid evidence too; never manufacture a reduction.
            RecordTransition("profile-ab-restored-before-natural-match"); WriteProgress();
            if (Environment.GetEnvironmentVariable("AARIS_LOBBY_NATURAL_MATCH") == "1") BeginNaturalMatch();
            else CompleteCase();
        }

        private static void HashProfileAB(ref ulong hash, int value)
        { unchecked { hash = (hash ^ (uint)value) * 1099511628211UL; } }

        private static void HashProfileAB(ref ulong hash, UnityEngine.Object value)
        { HashProfileAB(ref hash, value != null ? value.GetInstanceID() : 0); }

        private static void HashProfileAB(ref ulong hash, Matrix4x4 value)
        { for (int i = 0; i < 16; i++) HashProfileAB(ref hash, value[i].GetHashCode()); }

        private static ProfileWorld ReadProfileABWorld()
        {
            ulong hash = 1469598103934665603UL;
            var result = new ProfileWorld();
            HashProfileAB(ref hash, player); HashProfileAB(ref hash, player.transform.localToWorldMatrix);
            HashProfileAB(ref hash, player.GetComponent<AarisOfflineHealth>().CurrentHealth.GetHashCode());
            HashProfileAB(ref hash, matchCamera); HashProfileAB(ref hash, matchCamera.transform.localToWorldMatrix);
            HashProfileAB(ref hash, matchCamera.fieldOfView.GetHashCode()); HashProfileAB(ref hash, matchCamera.aspect.GetHashCode());
            HashProfileAB(ref hash, matchCamera.rect.GetHashCode()); HashProfileAB(ref hash, matchCamera.cullingMask);
            HashProfileAB(ref hash, matchCamera.nearClipPlane.GetHashCode()); HashProfileAB(ref hash, matchCamera.farClipPlane.GetHashCode());
            HashProfileAB(ref hash, matchCamera.enabled ? 1 : 0); HashProfileAB(ref hash, matchCamera.targetTexture);
            HashProfileAB(ref hash, matchCamera.allowHDR ? 1 : 0); HashProfileAB(ref hash, matchCamera.allowMSAA ? 1 : 0);
            HashProfileAB(ref hash, matchCamera.useOcclusionCulling ? 1 : 0); HashProfileAB(ref hash, matchCamera.layerCullSpherical ? 1 : 0);
            HashProfileAB(ref hash, QualitySettings.GetQualityLevel()); HashProfileAB(ref hash, QualitySettings.lodBias.GetHashCode());
            HashProfileAB(ref hash, QualitySettings.maximumLODLevel); HashProfileAB(ref hash, GraphicsSettings.useScriptableRenderPipelineBatching ? 1 : 0);
            float[] culling = matchCamera.layerCullDistances;
            for (int i = 0; i < culling.Length; i++) HashProfileAB(ref hash, culling[i].GetHashCode());
            HashProfileAB(ref hash, profileSun); HashProfileAB(ref hash, profileSun.transform.localToWorldMatrix);
            HashProfileAB(ref hash, profileSun.intensity.GetHashCode()); HashProfileAB(ref hash, profileSun.color.GetHashCode());
            int scenes = UnityEngine.SceneManagement.SceneManager.sceneCount;
            HashProfileAB(ref hash, scenes);
            for (int i = 0; i < scenes; i++)
            {
                var scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                HashProfileAB(ref hash, scene.handle); HashProfileAB(ref hash, scene.path.GetHashCode());
                HashProfileAB(ref hash, scene.isLoaded ? 1 : 0); HashProfileAB(ref hash, scene.rootCount);
            }
            Renderer[] renderers = Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.InstanceID);
            result.rendererCount = renderers.Length; HashProfileAB(ref hash, renderers.Length);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                HashProfileAB(ref hash, renderer); HashProfileAB(ref hash, renderer.localToWorldMatrix);
                HashProfileAB(ref hash, renderer.gameObject.activeInHierarchy ? 1 : 0); HashProfileAB(ref hash, renderer.enabled ? 1 : 0);
                HashProfileAB(ref hash, renderer.forceRenderingOff ? 1 : 0); HashProfileAB(ref hash, renderer.gameObject.layer);
                HashProfileAB(ref hash, (int)renderer.shadowCastingMode); HashProfileAB(ref hash, renderer.receiveShadows ? 1 : 0);
                if (renderer.enabled && renderer.gameObject.activeInHierarchy && !renderer.forceRenderingOff) result.activeRenderers++;
                if (renderer is SkinnedMeshRenderer skin)
                {
                    HashProfileAB(ref hash, skin.sharedMesh);
                    Transform[] bones = skin.bones;
                    for (int bone = 0; bone < bones.Length; bone++)
                        if (bones[bone] != null) HashProfileAB(ref hash, bones[bone].localToWorldMatrix);
                }
                else { MeshFilter filter = renderer.GetComponent<MeshFilter>(); if (filter != null) HashProfileAB(ref hash, filter.sharedMesh); }
                profileABMaterials.Clear(); renderer.GetSharedMaterials(profileABMaterials);
                HashProfileAB(ref hash, profileABMaterials.Count);
                for (int material = 0; material < profileABMaterials.Count; material++) HashProfileAB(ref hash, profileABMaterials[material]);
            }
            Terrain[] terrains = Object.FindObjectsByType<Terrain>(FindObjectsInactive.Include, FindObjectsSortMode.InstanceID);
            result.terrainCount = terrains.Length; HashProfileAB(ref hash, terrains.Length);
            for (int i = 0; i < terrains.Length; i++)
            {
                Terrain terrain = terrains[i]; HashProfileAB(ref hash, terrain); HashProfileAB(ref hash, terrain.terrainData);
                HashProfileAB(ref hash, terrain.transform.localToWorldMatrix); HashProfileAB(ref hash, terrain.materialTemplate);
                HashProfileAB(ref hash, terrain.enabled ? 1 : 0); HashProfileAB(ref hash, terrain.gameObject.activeInHierarchy ? 1 : 0);
                HashProfileAB(ref hash, terrain.drawHeightmap ? 1 : 0); HashProfileAB(ref hash, terrain.drawTreesAndFoliage ? 1 : 0);
                HashProfileAB(ref hash, terrain.treeDistance.GetHashCode()); HashProfileAB(ref hash, terrain.detailObjectDistance.GetHashCode());
                HashProfileAB(ref hash, terrain.detailObjectDensity.GetHashCode()); HashProfileAB(ref hash, terrain.treeBillboardDistance.GetHashCode());
                HashProfileAB(ref hash, terrain.heightmapPixelError.GetHashCode()); HashProfileAB(ref hash, terrain.basemapDistance.GetHashCode());
                if (terrain.enabled && terrain.gameObject.activeInHierarchy && terrain.drawHeightmap) result.visibleTerrains++;
            }
            LODGroup[] lods = Object.FindObjectsByType<LODGroup>(FindObjectsInactive.Include, FindObjectsSortMode.InstanceID);
            HashProfileAB(ref hash, lods.Length);
            for (int i = 0; i < lods.Length; i++)
            {
                HashProfileAB(ref hash, lods[i]); HashProfileAB(ref hash, lods[i].enabled ? 1 : 0);
                HashProfileAB(ref hash, lods[i].size.GetHashCode()); HashProfileAB(ref hash, lods[i].localReferencePoint.GetHashCode());
                LOD[] levels = lods[i].GetLODs();
                for (int level = 0; level < levels.Length; level++)
                {
                    HashProfileAB(ref hash, levels[level].screenRelativeTransitionHeight.GetHashCode());
                    HashProfileAB(ref hash, levels[level].fadeTransitionWidth.GetHashCode());
                    for (int n = 0; n < levels[level].renderers.Length; n++) HashProfileAB(ref hash, levels[level].renderers[n]);
                }
            }
            Canvas[] canvases = Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.InstanceID);
            result.canvasCount = canvases.Length; HashProfileAB(ref hash, canvases.Length);
            for (int i = 0; i < canvases.Length; i++)
            {
                Canvas canvas = canvases[i]; HashProfileAB(ref hash, canvas); HashProfileAB(ref hash, canvas.transform.localToWorldMatrix);
                HashProfileAB(ref hash, canvas.enabled ? 1 : 0); HashProfileAB(ref hash, canvas.gameObject.activeInHierarchy ? 1 : 0);
                HashProfileAB(ref hash, (int)canvas.renderMode); HashProfileAB(ref hash, canvas.sortingOrder);
                HashProfileAB(ref hash, canvas.scaleFactor.GetHashCode()); HashProfileAB(ref hash, canvas.pixelRect.GetHashCode());
                if (canvas.enabled && canvas.gameObject.activeInHierarchy) result.visibleCanvases++;
            }
            var graphics = Object.FindObjectsByType<UnityEngine.UI.Graphic>(FindObjectsInactive.Include, FindObjectsSortMode.InstanceID);
            HashProfileAB(ref hash, graphics.Length);
            for (int i = 0; i < graphics.Length; i++)
            {
                var graphic = graphics[i]; HashProfileAB(ref hash, graphic); HashProfileAB(ref hash, graphic.rectTransform.localToWorldMatrix);
                HashProfileAB(ref hash, graphic.rectTransform.rect.GetHashCode()); HashProfileAB(ref hash, graphic.color.GetHashCode());
                HashProfileAB(ref hash, graphic.enabled ? 1 : 0); HashProfileAB(ref hash, graphic.gameObject.activeInHierarchy ? 1 : 0);
                HashProfileAB(ref hash, graphic.material); HashProfileAB(ref hash, graphic.mainTexture);
                HashProfileAB(ref hash, graphic.canvasRenderer.GetAlpha().GetHashCode());
                if (graphic is UnityEngine.UI.Text text) HashProfileAB(ref hash, (text.text ?? "").GetHashCode());
            }
            CanvasGroup[] groups = Object.FindObjectsByType<CanvasGroup>(FindObjectsInactive.Include, FindObjectsSortMode.InstanceID);
            HashProfileAB(ref hash, groups.Length);
            for (int i = 0; i < groups.Length; i++)
            {
                HashProfileAB(ref hash, groups[i]); HashProfileAB(ref hash, groups[i].alpha.GetHashCode());
                HashProfileAB(ref hash, groups[i].enabled ? 1 : 0); HashProfileAB(ref hash, groups[i].gameObject.activeInHierarchy ? 1 : 0);
                HashProfileAB(ref hash, groups[i].ignoreParentGroups ? 1 : 0);
            }
            Array roster = Get<Array>(profileABDirector, "rivals");
            result.spawnedRivals = Get<int>(profileABDirector, "spawnedRivals"); HashProfileAB(ref hash, result.spawnedRivals);
            HashProfileAB(ref hash, Get<int>(profileABDirector, "activeRivals")); HashProfileAB(ref hash, roster.Length);
            for (int i = 0; i < roster.Length; i++)
            {
                Component actor = roster.GetValue(i) as Component; HashProfileAB(ref hash, actor);
                if (actor == null) continue;
                HashProfileAB(ref hash, actor.transform.localToWorldMatrix); HashProfileAB(ref hash, actor.gameObject.activeInHierarchy ? 1 : 0);
                AarisOfflineHealth health = actor.GetComponent<AarisOfflineHealth>();
                if (health != null) HashProfileAB(ref hash, health.CurrentHealth.GetHashCode());
            }
            result.signature = hash.ToString("X16");
            return result;
        }

        private static string RestoreProfileAB()
        {
            if (!profileABActive && !profileABLoopInstalled) return null;
            profileABActive = false;
            var errors = new List<string>();
            try { if (profileABDraws.Valid) profileABDraws.Dispose(); }
            catch (Exception error) { errors.Add("draw counter: " + error.Message); }
            try { if (profileABPasses.Valid) profileABPasses.Dispose(); }
            catch (Exception error) { errors.Add("SetPass counter: " + error.Message); }
            try
            {
                if (profileABLoopInstalled)
                { PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop(); EditProfileABLoop(ref loop, false); PlayerLoop.SetPlayerLoop(loop); }
            }
            catch (Exception error) { errors.Add("published-frame hook: " + error.Message); }
            profileABLoopInstalled = false;
            // Restore this temporary switch to its existing profile owner.
            // The normal session cleanup remains the sole owner of restoring
            // original project references and disposing the Adreno clone.
            try { if (qaPipeline != null) QualitySettings.renderPipeline = qaPipeline; }
            catch (Exception error) { errors.Add("target quality reference: " + error.Message); }
            try { if (qaPipeline != null) GraphicsSettings.defaultRenderPipeline = qaPipeline; }
            catch (Exception error) { errors.Add("target default reference: " + error.Message); }
            try { if (profileSun != null) profileSun.shadows = profileABConfiguredSun; }
            catch (Exception error) { errors.Add("target sun: " + error.Message); }
            try { Time.timeScale = profileABOriginalTimeScale; }
            catch (Exception error) { errors.Add("time scale: " + error.Message); }
            if (sample != null && sample.profileAB != null)
            {
                sample.profileAB.restoredTargetProfile = qaPipeline != null && QualitySettings.renderPipeline == qaPipeline &&
                    GraphicsSettings.defaultRenderPipeline == qaPipeline && sample.renderProfile.configured.Matches(qaPipeline) &&
                    profileSun != null && profileSun.shadows == profileABConfiguredSun;
                sample.profileAB.restoredTimeScale = Mathf.Approximately(Time.timeScale, profileABOriginalTimeScale);
                if (!sample.profileAB.restoredTargetProfile || !sample.profileAB.restoredTimeScale) errors.Add("target profile or time scale did not restore");
            }
            profileABDirector = null;
            return errors.Count == 0 ? null : "PROFILE_AB_RESTORE_FAILED: " + string.Join("; ", errors);
        }

        private static void ProfileABBeforeReload()
        {
            if (!profileABActive) return;
            if (sample != null && sample.profileAB != null)
            { sample.profileAB.status = "INVALID"; sample.profileAB.error = "Assembly reload interrupted render-only comparison"; }
            string failure = RestoreProfileAB();
            // An interrupted run cannot retain a clone whose restoration
            // owner is about to be lost on domain reload. Use that existing
            // owner to restore project references before its statics unload.
            string ownerFailure = RestoreQaRenderProfile();
            pendingFailure = "PROFILE_AB_INTERRUPTED_BY_RELOAD_OR_PLAY_EXIT\n" + failure + "\n" + ownerFailure;
            WriteProgress();
        }

        private static void ProfileABPlayModeChanged(PlayModeStateChange state)
        { if (state == PlayModeStateChange.ExitingPlayMode && profileABActive) ProfileABBeforeReload(); }

        private static void BeginNaturalMatch()
        {
            naturalDirector = Object.FindFirstObjectByType<AarisOfflineBRDirector>();
            naturalHealth = player.GetComponent<AarisOfflineHealth>();
            Require(naturalDirector != null && naturalDirector.isActiveAndEnabled && naturalHealth != null && !naturalHealth.IsDead,
                "NATURAL_MATCH_REQUIRES_REAL_ACTIVE_DIRECTOR_AND_LIVING_PLAYER");
            naturalRoster = Get<Array>(naturalDirector, "rivals");
            naturalProbes = new NaturalProbe[naturalRoster.Length];
            float seconds;
            if (!float.TryParse(Environment.GetEnvironmentVariable("AARIS_LOBBY_NATURAL_SECONDS"),
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out seconds) ||
                float.IsNaN(seconds) || float.IsInfinity(seconds)) seconds = 75f;
            sample.natural = new NaturalMatch { targetSeconds = Mathf.Clamp(seconds, 60f, 90f) };
            naturalBegan = naturalLastSample = Time.time;
            naturalNextSample = naturalNextCheckpoint = Time.time;
            naturalPreviousPlayer = player.transform.position;
            Vector3 inland = -naturalPreviousPlayer; inland.y = 0f;
            naturalHeading = inland.sqrMagnitude > 1f ? Mathf.Atan2(inland.x, inland.z) * Mathf.Rad2Deg : Get<float>(player, "yaw");
            naturalLookGain = Mathf.Max(.01f, Get<float>(player, "lookSensitivity") / .12f *
                Mathf.Clamp(720f / Mathf.Max(360f, Screen.height), .75f, 1.5f));
            naturalBlockedSince = -1f; naturalDetourUntil = 0f;
            naturalEscapeUntil = 0f;
            naturalLookTarget = null; naturalPhoto = naturalFailure = null;
            naturalPhotoIndex = 0; naturalObservedFrame = -1; naturalDone = false;
            // These are pure classifier controls. No damage is injected into
            // health, and self/zone/fall/world losses cannot satisfy combat.
            sample.natural.damageNegativeControls =
                !IsNaturalCombatSource(null, AarisDamageKind.Zone) &&
                !IsNaturalCombatSource(player.gameObject, AarisDamageKind.Impact) &&
                !IsNaturalCombatSource(naturalDirector.gameObject, AarisDamageKind.Bullet);
            Require(sample.natural.damageNegativeControls, "NATURAL_DAMAGE_NEGATIVE_CONTROLS_FAILED");
            naturalHealth.Damaged += NaturalDamageSource;
            naturalHealth.DamageReceived += NaturalDamageReceived;
            naturalObserver = player.gameObject.AddComponent<AarisRivalPoseFrameObserver>();
            naturalObserver.Completed = ObserveNaturalFrame;
            player.SetEditorLocomotionQAInput(Vector2.zero);
            stage = 8;
            RecordTransition("natural-match-begin");
            WriteProgress();
        }

        private static void ObserveNaturalFrame()
        {
            if (stage != 8 || ending || naturalDone || naturalObservedFrame == Time.frameCount) return;
            naturalObservedFrame = Time.frameCount;
            try
            {
                NaturalMatch observed = sample.natural;
                float now = Time.time, elapsed = now - naturalBegan, dt = Mathf.Clamp(Time.deltaTime, 0f, .3334f);
                observed.observedSeconds = elapsed;
                observed.completedFrames++;
                Vector3 here = player.transform.position, travelled = here - naturalPreviousPlayer;
                travelled.y = 0f;
                observed.playerMetres += travelled.magnitude;
                observed.maximumPlayerStep = Mathf.Max(observed.maximumPlayerStep, travelled.magnitude);
                Require(travelled.magnitude < Mathf.Max(3f, 8f * dt + .3f), "NATURAL_PLAYER_POSITION_DISCONTINUITY");
                naturalPreviousPlayer = here;
                if (naturalHealth.IsDead)
                {
                    observed.playerDied = true;
                    naturalFailure = "NATURAL_ROUTE_COVERAGE_ENDED_BY_PLAYER_DEATH_AT_" + elapsed.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + "_SECONDS";
                    naturalPhoto = "natural-match-death";
                    naturalDone = true;
                    player.CancelAutoSprint();
                    player.SetEditorLocomotionQAInput(Vector2.zero);
                    return;
                }
                Require(Mathf.Abs(Time.timeScale - 1f) < .0001f && naturalDirector.isActiveAndEnabled && player.isActiveAndEnabled,
                    "NATURAL_MATCH_LOST_NORMAL_CLOCK_OR_PRODUCTION_AUTHORITY");
                bool blocked = elapsed > 2f && travelled.magnitude < Mathf.Max(.001f, Mathf.Min(dt, .15f) * .2f) &&
                    player.GetComponent<CharacterController>().isGrounded;
                if (blocked)
                {
                    observed.blockedFrames++; observed.blockedSeconds += dt;
                    if (naturalBlockedSince < 0f) naturalBlockedSince = now;
                    if (now - naturalBlockedSince > 1.2f)
                    {
                        naturalHeading += 65f; naturalDetourUntil = now + 5f; naturalBlockedSince = now;
                    }
                }
                else naturalBlockedSince = -1f;
                if (now >= naturalNextSample)
                {
                    SampleNaturalRoster(now, Mathf.Max(.001f, now - naturalLastSample));
                    naturalLastSample = now; naturalNextSample = now + .25f;
                }
                ObserveNaturalShots();
                if (elapsed >= observed.targetSeconds)
                {
                    naturalPhoto = "natural-match-end"; naturalDone = true;
                    player.CancelAutoSprint();
                    player.SetEditorLocomotionQAInput(Vector2.zero);
                    return;
                }
                if (elapsed >= observed.targetSeconds * .5f && (naturalPhotoIndex & 2) == 0)
                { naturalPhotoIndex |= 2; naturalPhoto = "natural-match-midpoint"; }
                // A slow inland zigzag uses the production motor's normal
                // walk/collision/shoreline path. Obstructions only change the
                // next stick direction; no Transform or capsule Move is issued.
                float routeYaw = naturalHeading + (now < naturalDetourUntil ? 0f :
                    Mathf.Sin(elapsed * .055f) * 24f);
                Vector3 wish = Quaternion.Euler(0f, routeYaw, 0f) * Vector3.forward;
                bool escaping = now < naturalEscapeUntil || naturalHealth.CurrentHealth < 75f;
                if (escaping)
                {
                    observed.evasionFrames++;
                    if (!player.IsAutoSprinting) player.ToggleAutoSprint();
                }
                else player.CancelAutoSprint();
                float yaw = Get<float>(player, "yaw"), lookYaw = routeYaw + (escaping ? 0f : Mathf.Sin(elapsed * .16f) * 155f);
                if (!escaping && naturalLookTarget != null)
                {
                    Vector3 toward = naturalLookTarget.position - here;
                    if (toward.sqrMagnitude < 120f * 120f)
                        lookYaw = Mathf.Atan2(toward.x, toward.z) * Mathf.Rad2Deg;
                }
                float turn = escaping ? 120f : 65f;
                float yawStep = Mathf.Clamp(Mathf.DeltaAngle(yaw, lookYaw), -turn * dt, turn * dt);
                float pitchStep = Mathf.Clamp(6f - Get<float>(player, "pitch"), -25f * dt, 25f * dt);
                player.ForwardLookDelta(new Vector2(yawStep / (.18f * naturalLookGain), -pitchStep / (.15f * naturalLookGain)));
                Vector3 local = Quaternion.Euler(0f, -Get<float>(player, "yaw"), 0f) * wish;
                player.SetEditorLocomotionQAInput(new Vector2(local.x, local.z) * (escaping ? 1f : .70f));
            }
            catch (Exception error)
            {
                naturalFailure = error.ToString(); naturalPhoto = "natural-match-failure"; naturalDone = true;
                if (player != null) { player.CancelAutoSprint(); player.SetEditorLocomotionQAInput(Vector2.zero); }
            }
        }

        private static void SampleNaturalRoster(float now, float dt)
        {
            NaturalMatch observed = sample.natural;
            Vector3 here = player.transform.position;
            float elapsed = now - naturalBegan, nearest = float.PositiveInfinity, bestLook = float.PositiveInfinity;
            Transform nextLook = null;
            int closeActors = 0, approachedActors = 0;
            observed.peakSpawned = Mathf.Max(observed.peakSpawned, Get<int>(naturalDirector, "spawnedRivals"));
            observed.peakAlive = Mathf.Max(observed.peakAlive, Get<int>(naturalDirector, "activeRivals"));
            for (int i = 0; i < naturalRoster.Length; i++)
            {
                Component actor = naturalRoster.GetValue(i) as Component;
                NaturalProbe probe = naturalProbes[i];
                if (actor == null) continue;
                if (probe == null)
                {
                    float firstDistance = Vector3.Distance(here, actor.transform.position);
                    var record = new NaturalActor { slot = i, instanceId = actor.GetInstanceID(),
                        firstObservedAt = elapsed, firstDistance = firstDistance };
                    probe = new NaturalProbe { actor = actor, pose = actor.transform,
                        health = actor.GetComponent<AarisOfflineHealth>(), previousPosition = actor.transform.position,
                        previousMagazine = Get<int>(actor, "carriedMagazine"), previousGun = Get<object>(actor, "carriedGun"),
                        previousTarget = Get<Transform>(actor, "target"), record = record };
                    naturalProbes[i] = probe; observed.actors.Add(record);
                    if (firstDistance < 25f) observed.nearFaceSpawns++;
                    Require(IsNaturalCombatSource(actor.gameObject, AarisDamageKind.Bullet) &&
                        !IsNaturalCombatSource(actor.gameObject, AarisDamageKind.Zone) &&
                        !IsNaturalCombatSource(actor.gameObject, AarisDamageKind.Impact), "RIVAL_SOURCE_CLASSIFIER_CONTROL_FAILED");
                    observed.sourceClassifierChecks++;
                }
                if (probe.record.instanceId != actor.GetInstanceID())
                { observed.originalRosterPreserved = false; throw new InvalidOperationException("NATURAL_ROSTER_SLOT_REPLACED"); }
                NaturalActor trace = probe.record;
                if (probe.health == null || probe.health.IsDead || !actor.gameObject.activeInHierarchy) continue;
                Vector3 position = probe.pose.position, travel = position - probe.previousPosition;
                travel.y = 0f;
                observed.maximumRivalStep = Mathf.Max(observed.maximumRivalStep, travel.magnitude);
                Require(travel.magnitude < Mathf.Max(3f, dt * 8f + 1f), "NATURAL_RIVAL_POSITION_DISCONTINUITY_SLOT_" + i);
                trace.travelMetres += travel.magnitude;
                Vector3 towardPlayer = here - probe.previousPosition; towardPlayer.y = 0f;
                float approach = towardPlayer.sqrMagnitude > .01f ? Vector3.Dot(travel, towardPlayer.normalized) : 0f;
                if (approach > dt * .40f)
                { trace.approachMetres += approach; probe.consecutiveApproach += dt; }
                else probe.consecutiveApproach = 0f;
                trace.longestConsecutiveApproach = Mathf.Max(trace.longestConsecutiveApproach, probe.consecutiveApproach);
                probe.previousPosition = position;
                float distance = Vector3.Distance(here, position);
                nearest = Mathf.Min(nearest, distance); trace.minimumDistance = Mathf.Min(trace.minimumDistance, distance);
                if (distance > 110f) continue;
                GameObject rig = Get<GameObject>(actor, "visualRoot");
                bool posed = rig != null && rig.activeInHierarchy && !Get<bool>(actor, "detailedRenderingSuppressed") &&
                    Get<int>(actor, "rivalPoseAppliedFrame") == Time.frameCount;
                if (!posed || !NaturalSight(probe.pose)) continue;
                // Looking around is camera input, and does not relocate an
                // enemy or alter its target, cognition or visibility flags.
                float lookScore = distance + (trace.firstVisibleCloseAt < 0f ? -80f : 0f);
                if (lookScore < bestLook) { bestLook = lookScore; nextLook = probe.pose; }
                Vector3 viewport = matchCamera.WorldToViewportPoint(position + Vector3.up * 1.2f);
                if (distance > 95f || viewport.z <= 0f || viewport.x <= 0f || viewport.x >= 1f || viewport.y <= 0f || viewport.y >= 1f) continue;
                trace.completedPoseSamples++; observed.completedPoseSamples++;
                trace.lastVisibleCloseAt = elapsed;
                if (trace.firstVisibleCloseAt < 0f) trace.firstVisibleCloseAt = elapsed;
                if (observed.firstVisibleContact < 0f)
                {
                    observed.firstVisibleContact = elapsed;
                    if ((naturalPhotoIndex & 1) == 0)
                    { naturalPhotoIndex |= 1; naturalPhoto = "natural-first-contact"; }
                }
            }
            naturalLookTarget = nextLook;
            // Contacts remain evidence after an original opponent is killed
            // or its corpse is retired by normal gameplay.
            for (int i = 0; i < observed.actors.Count; i++)
            {
                NaturalActor trace = observed.actors[i];
                if (trace.firstVisibleCloseAt >= 0f) closeActors++;
                if (trace.firstVisibleCloseAt >= 0f && trace.approachMetres >= 8f && trace.longestConsecutiveApproach >= .75f) approachedActors++;
            }
            observed.closeActors = closeActors; observed.approachedActors = approachedActors;
            if (now < naturalNextCheckpoint && !naturalDone) return;
            naturalNextCheckpoint = now + 10f;
            var checkpoint = new NaturalCheckpoint { seconds = elapsed, gameTime = now, playerPosition = here,
                cameraPosition = matchCamera.transform.position, health = naturalHealth.CurrentHealth,
                nearestDistance = float.IsPositiveInfinity(nearest) ? -1f : nearest,
                spawned = Get<int>(naturalDirector, "spawnedRivals"), alive = Get<int>(naturalDirector, "activeRivals"),
                closeActors = closeActors, approachedActors = approachedActors, rivalDamageEvents = observed.rivalDamageEvents,
                spentRoundsAtPlayer = observed.spentRoundsAtPlayer, matchElapsed = naturalDirector.MatchElapsed,
                pacingTicks = naturalDirector.PacingTickCount, strategicOrders = naturalDirector.StrategicOrderCount,
                spawnPass = Get<int>(naturalDirector, "spawnPasses"), attemptedSlot = Get<int>(naturalDirector, "attemptedSlots"),
                spawnComplete = Get<bool>(naturalDirector, "spawnComplete"), nextSpawnAt = Get<float>(naturalDirector, "nextSpawn"),
                nextPacingAt = Get<float>(naturalDirector, "nextMatchPacingAt"),
                lastPlayerCombatAt = Get<float>(naturalDirector, "lastPlayerCombatAt"),
                lastPlayerEncounterAt = Get<float>(naturalDirector, "lastPlayerEncounterAt"),
                pacingTravelSpeed = Get<float>(naturalDirector, "pacingTravelSpeed"),
                pacingTravelDirection = Get<Vector3>(naturalDirector, "pacingTravelDirection") };
            ObserveNaturalPressure(checkpoint, now, here);
            observed.checkpoints.Add(checkpoint);
        }

        private static void ObserveNaturalPressure(NaturalCheckpoint checkpoint, float now, Vector3 here)
        {
            // Read the existing roster/intent arrays only at the established
            // ten-second checkpoint. Never tick, repath, move or arm an actor.
            // The production cap is three leases; record any excess explicitly
            // without letting diagnostic output grow with the full roster.
            byte[] kinds = Get<byte[]>(naturalDirector, "strategicKinds");
            byte[] stages = Get<byte[]>(naturalDirector, "pressureApproachStages");
            Vector3[] goals = Get<Vector3[]>(naturalDirector, "strategicWaypoints");
            float[] until = Get<float[]>(naturalDirector, "strategicUntil");
            float[] repath = Get<float[]>(naturalDirector, "pressureRepathAt");
            float[] progressAt = Get<float[]>(naturalDirector, "pressureProgressAt");
            float[] retryAt = Get<float[]>(naturalDirector, "pressureRetryAfter");
            Vector3[] progressOrigins = Get<Vector3[]>(naturalDirector, "pressureProgressOrigins");
            Vector3[] progressGoals = Get<Vector3[]>(naturalDirector, "pressureProgressGoals");
            for (int slot = 0; slot < naturalProbes.Length; slot++)
            {
                if (kinds[slot] != 1 || until[slot] <= now) continue;
                NaturalProbe probe = naturalProbes[slot];
                if (probe == null || probe.actor == null || probe.health == null || probe.health.IsDead ||
                    !probe.actor.gameObject.activeInHierarchy) continue;
                checkpoint.activePressureOrders++;
                if (checkpoint.pressure.Count >= 3) { checkpoint.omittedPressureSnapshots++; continue; }
                Component actor = probe.actor;
                Require(ReferenceEquals(naturalRoster.GetValue(slot), actor) &&
                    actor.GetInstanceID() == probe.record.instanceId, "NATURAL_PRESSURE_ORIGINAL_ROSTER_CHANGED");
                AarisWeaponSpec gun = Get<AarisWeaponSpec>(actor, "carriedGun");
                int magazine = Get<int>(actor, "carriedMagazine"), reserve = Get<int>(actor, "carriedReserve");
                Vector3 position = probe.pose.position;
                Transform target = Get<Transform>(actor, "target");
                string gunId = gun != null ? gun.id : "unarmed";
                if (probe.record.pressureCheckpointSamples++ == 0) probe.record.firstPressureGunId = gunId;
                probe.record.lastPressureGunId = gunId;
                checkpoint.pressure.Add(new NaturalPressureSnapshot {
                    slot = slot, instanceId = probe.record.instanceId, kind = kinds[slot], stage = stages[slot],
                    gunId = gunId, gunCategory = gun != null ? gun.category : "unarmed", magazine = magazine, reserve = reserve,
                    sightRange = (float)actor.GetType().GetProperty("SightRange", InstanceFields).GetValue(actor),
                    fireRange = (float)actor.GetType().GetProperty("FireRange", InstanceFields).GetValue(actor),
                    actorPosition = position, playerPosition = here, goalPosition = goals[slot],
                    actorForward = probe.pose.forward, horizontalVelocity = Get<Vector3>(actor, "horizontalVelocity"),
                    playerDistance = Vector3.Distance(position, here), goalPlayerDistance = PlanarDistance(goals[slot], here),
                    routeRemainingMetres = PlanarDistance(position, goals[slot]),
                    targetIsPlayer = target == player.transform, hasTarget = target != null,
                    canSee = Get<bool>(actor, "canSee"), virtualBody = Get<bool>(actor, "virtualBody"),
                    cameraRelevant = Get<bool>(actor, "lastCameraRelevant"), unarmedOrEmpty = gun == null || magazine <= 0 && reserve <= 0,
                    orderExpiresAt = until[slot], repathDueAt = repath[slot], progressCheckAt = progressAt[slot], retryAfterAt = retryAt[slot],
                    nextThinkAt = Get<float>(actor, "nextThink"), nextAttackAt = Get<float>(actor, "nextAttack"),
                    coverUntil = Get<float>(actor, "coverUntil"), healingUntil = Get<float>(actor, "healingUntil"),
                    progressOrigin = progressOrigins[slot], progressGoal = progressGoals[slot],
                    progressOriginalMetres = PlanarDistance(progressOrigins[slot], progressGoals[slot]),
                    progressRemainingMetres = PlanarDistance(position, progressGoals[slot])
                });
            }
        }

        private static float PlanarDistance(Vector3 from, Vector3 to)
        {
            Vector3 delta = to - from; delta.y = 0f;
            return delta.magnitude;
        }

        private static void ObserveNaturalShots()
        {
            // Consecutive completed production frames, not 4Hz snapshots:
            // an intervening target switch must never credit a PvP shot to
            // the player. Only the native actor's own Update spends ammo.
            for (int i = 0; i < naturalProbes.Length; i++)
            {
                NaturalProbe probe = naturalProbes[i];
                if (probe == null || probe.actor == null || probe.health == null || probe.health.IsDead ||
                    (probe.pose.position - player.transform.position).sqrMagnitude > 110f * 110f) continue;
                int magazine = Get<int>(probe.actor, "carriedMagazine");
                float attackDeadline = Get<float>(probe.actor, "nextAttack");
                object gun = Get<object>(probe.actor, "carriedGun");
                Transform target = Get<Transform>(probe.actor, "target");
                if (probe.previousShotFrame == Time.frameCount - 1 && gun != null && ReferenceEquals(gun, probe.previousGun) &&
                    target == player.transform && probe.previousTarget == player.transform && magazine == probe.previousMagazine - 1 &&
                    probe.previousAttackDeadline <= Time.time && attackDeadline > Time.time && attackDeadline > probe.previousAttackDeadline)
                {
                    probe.record.spentRoundsAtPlayer++; sample.natural.spentRoundsAtPlayer++;
                    if (sample.natural.firstObservedShot < 0f) sample.natural.firstObservedShot = Time.time - naturalBegan;
                }
                probe.previousShotFrame = Time.frameCount; probe.previousMagazine = magazine;
                probe.previousGun = gun; probe.previousTarget = target; probe.previousAttackDeadline = attackDeadline;
            }
        }

        private static bool NaturalSight(Transform actor)
        {
            Vector3 offset = actor.position + Vector3.up * 1.2f - matchCamera.transform.position;
            float distance = offset.magnitude;
            if (distance < .01f) return false;
            int count = Physics.RaycastNonAlloc(new Ray(matchCamera.transform.position, offset / distance), naturalSightHits,
                distance + 2f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            if (count == naturalSightHits.Length) return false; // Ambiguous crowd/cover never counts as visibility.
            Collider first = null; float closest = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                Collider collider = naturalSightHits[i].collider;
                if (collider == null || collider.transform == player.transform || collider.transform.IsChildOf(player.transform)) continue;
                if (naturalSightHits[i].distance >= closest) continue;
                closest = naturalSightHits[i].distance; first = collider;
            }
            return first != null && (first.transform == actor || first.transform.IsChildOf(actor));
        }

        private static bool IsNaturalCombatSource(GameObject source, AarisDamageKind kind)
        {
            if ((kind != AarisDamageKind.Bullet && kind != AarisDamageKind.Explosion) || source == null ||
                player == null || source == player.gameObject || naturalRoster == null) return false;
            for (int i = 0; i < naturalRoster.Length; i++)
                if (naturalRoster.GetValue(i) is Component actor && actor != null && actor.gameObject == source) return true;
            return false;
        }

        private static void NaturalDamageSource(AarisOfflineHealth receiver, float amount, GameObject source)
        {
            if (stage != 8 || naturalDone || receiver != naturalHealth) return;
            damageSource = source; damageAmount = amount; damageFrame = Time.frameCount; damageRevision = receiver.DamageRevision;
        }

        private static void NaturalDamageReceived(AarisOfflineHealth receiver, AarisDamageNotice notice)
        {
            if (stage != 8 || naturalDone || receiver != naturalHealth) return;
            NaturalMatch observed = sample.natural;
            bool paired = damageFrame == Time.frameCount && damageRevision == receiver.DamageRevision &&
                Mathf.Abs(damageAmount - notice.Amount) < .001f;
            if (paired && IsNaturalCombatSource(damageSource, notice.Kind))
            {
                observed.rivalDamageEvents++; observed.rivalDamageAmount += notice.Amount;
                naturalEscapeUntil = Time.time + 7f;
                if (observed.firstIncomingDamage < 0f) observed.firstIncomingDamage = Time.time - naturalBegan;
                for (int i = 0; i < naturalProbes.Length; i++)
                    if (naturalProbes[i] != null && naturalProbes[i].actor != null && naturalProbes[i].actor.gameObject == damageSource)
                    { naturalProbes[i].record.sourceDamageEvents++; break; }
            }
            else
            {
                observed.ignoredDamageEvents++;
                if (!paired) observed.unpairedDamageEvents++;
                if (notice.Kind == AarisDamageKind.Zone) observed.ignoredZoneEvents++;
                if (notice.Kind == AarisDamageKind.Impact) observed.ignoredImpactEvents++;
            }
            damageSource = null; damageAmount = -1f;
        }

        private static void CleanupNaturalMatch()
        {
            if (naturalHealth != null)
            { naturalHealth.Damaged -= NaturalDamageSource; naturalHealth.DamageReceived -= NaturalDamageReceived; }
            if (naturalObserver != null)
            { naturalObserver.Completed = null; Object.Destroy(naturalObserver); naturalObserver = null; }
            if (player != null) { player.ClearEditorLocomotionQAInput(); player.CancelAutoSprint(); }
            naturalHealth = null; naturalDirector = null; naturalRoster = null; naturalProbes = null;
        }

        private static void ObservePresentation()
        {
            if (drop == null || matchCamera == null) return;
            if (Held)
            {
                Require(cover != null && cover.alpha >= .999f, "GROUND_WORLD_EXPOSED_BEFORE_FLIGHT_RELEASE");
                Require(!matchCamera.enabled, "MATCH_CAMERA_ENABLED_WHILE_LOBBY_HOLDS_FLIGHT");
                Require(drop.Phase == AarisOfflineDrop.DropPhase.InPlane, "HELD_FLIGHT_LEFT_BOARDING_PHASE");
                Require(Get<float>(drop, "flightProgress") == 0f, "HELD_FLIGHT_CLOCK_ADVANCED");
            }
            if (stage == 5 && sample.transitions.Count < 24) RecordTransition("handoff");
        }

        private static void BeforeCamera(ScriptableRenderContext context, Camera camera)
        {
            if (!initialised || ending || sample == null || camera == null) return;
            try
            {
                // Render callbacks can run between Editor update callbacks.
                // Resolve ownership here as well so the first actual game
                // camera render cannot escape observation on a fast load.
                if (loader != null)
                {
                    if (drop == null) drop = Get<AarisOfflineDrop>(loader, "flight");
                    if (matchCamera == null) matchCamera = Get<Camera>(loader, "matchCamera");
                }
                if (player == null && drop != null) player = drop.GetComponent<AarisThirdPersonPlayer>();
                if (camera.cameraType != CameraType.Game ||
                    camera.gameObject.scene.path != AarisMatchLoading.WorldScenePath) return;
                // The Editor's GameView renderer can temporarily bind its RT
                // to the real main camera. Keep that camera in the ownership
                // checks; unrelated offscreen world cameras do not expose it.
                if (camera != matchCamera && camera.targetTexture != null) return;
                Require(!Held, "WORLD_CAMERA_RENDERED_BEFORE_START_READINESS_RELEASE");
                if (camera != matchCamera) return;
                sample.mainCameraRenderedFrames++;
                if (sample.firstFlightFrame != 0) return;
                Require(drop != null && drop.Phase == AarisOfflineDrop.DropPhase.InPlane &&
                    Get<bool>(drop, "planeReady") && player != null &&
                    player.GetComponent<AarisCharacterVisual>().HasWorkingHumanoid,
                    "FIRST_WORLD_CAMERA_RENDER_PRECEDED_REAL_FLIGHT_AND_RIG");
                ValidateBoardedAircraft();
                Require(previewRoot == null && portraitCamera == null &&
                    (loader == null || Get<Light>(loader, "previewLight") == null),
                    "PREVIEW_NATIVE_TEARDOWN_MUST_FINISH_BEFORE_FLIGHT_REVEAL");
                sample.nativePreviewRetiredBeforeReveal = true;
                sample.firstFlightFrame = Time.frameCount;
                sample.firstCameraPosition = camera.transform.position;
                sample.firstPlayerPosition = player.transform.position;
                sample.firstCameraClearance = TerrainClearance(camera.transform.position);
                sample.firstPlayerClearance = TerrainClearance(player.transform.position);
                Require(sample.firstCameraClearance > 100f && sample.firstPlayerClearance > 100f,
                    "FIRST_WORLD_FRAME_IS_AT_GROUND_INSTEAD_OF_AIRCRAFT");
                sample.noGroundCameraExposure = true;
            }
            catch (Exception error) { pendingFailure = error.ToString(); }
        }

        private static void AfterCamera(ScriptableRenderContext context, Camera camera)
        {
            ObservePortraitCamera(camera);
            if (profileABActive && camera != null) RecordProfileABCamera(camera);
            if (camera == null || camera != matchCamera || !initialised || ending || sample == null) return;
            mainCameraEndCallbacks++;
            lastMainCameraEndFrame = Time.frameCount;
            lastMainCameraEndWall = EditorApplication.timeSinceStartup;
            lastMainCameraWidth = camera.pixelWidth; lastMainCameraHeight = camera.pixelHeight;
            // Only distinct actual-match frames count. Repeated photograph
            // renders cannot inflate coverage of the moving natural observer.
            if (stage == 8 && lastNaturalCameraEndFrame != Time.frameCount)
            { lastNaturalCameraEndFrame = Time.frameCount; sample.naturalNativeCameraFrames++; }
        }

        private static void ObservePortraitCamera(Camera camera)
        {
            if (camera != portraitCamera || !initialised || ending || sample == null) return;
            try
            {
                portraitRenderedFrame = Time.frameCount;
                lastPortraitRenderer = portraitCamera.GetUniversalAdditionalCameraData().scriptableRenderer as UniversalRenderer;
                Require(lastPortraitRenderer != null && usesDepthPriming != null, "PORTRAIT_RENDERER_DIAGNOSTIC_UNAVAILABLE");
                lastPortraitUsedDepthPriming = (bool)usesDepthPriming.GetValue(lastPortraitRenderer);
                Require(!lastPortraitUsedDepthPriming, "PORTRAIT_RENDER_USED_DEPTH_PRIMING");
                sample.portraitUnprimedNativeFrames++;
            }
            catch (Exception error) { pendingFailure = error.ToString(); }
        }

        private static void CapturePortraitRendererState()
        {
            var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            Require(pipeline != null && portraitCamera != null, "PORTRAIT_NATIVE_PIPELINE_MISSING");
            var pipelineState = new SerializedObject(pipeline);
            var cameraState = new SerializedObject(portraitCamera.GetUniversalAdditionalCameraData());
            int index = cameraState.FindProperty("m_RendererIndex").intValue;
            if (index < 0) index = pipelineState.FindProperty("m_DefaultRendererIndex").intValue;
            var renderers = pipelineState.FindProperty("m_RendererDataList");
            Require(index >= 0 && index < renderers.arraySize, "PORTRAIT_RENDERER_INDEX_INVALID");
            portraitRendererAsset = renderers.GetArrayElementAtIndex(index).objectReferenceValue as UniversalRendererData;
            Require(portraitRendererAsset != null, "PORTRAIT_RENDERER_ASSET_MISSING");
            portraitRendererSnapshot = EditorJsonUtility.ToJson(portraitRendererAsset);
            originalPortraitDepthPriming = portraitRendererAsset.depthPrimingMode;
        }

        private static void ValidatePortraitRendererRestored(bool describe)
        {
            Require(lastPortraitRenderer != null && lastPortraitRenderer.depthPrimingMode == originalPortraitDepthPriming &&
                (loader == null || Get<UniversalRenderer>(loader, "previewDepthRenderer") == null),
                "PORTRAIT_DEPTH_PRIMING_SCOPE_LEAKED_TO_NEXT_CAMERA");
            Require(portraitRendererAsset != null && portraitRendererSnapshot == EditorJsonUtility.ToJson(portraitRendererAsset),
                "PORTRAIT_CHANGED_SHARED_RENDERER_ASSET");
            sample.portraitRendererRestored = sample.portraitRendererAssetUnchanged = true;
            if (!describe || loader == null) return;
            RenderTexture target = Get<RenderTexture>(loader, "previewTexture");
            sample.portraitDiagnostics.Add("frame=" + Time.frameCount + " completed=" + portraitRenderedFrame +
                " target=" + target.width + "x" + target.height + " color=" + target.graphicsFormat +
                " depth=" + target.depthStencilFormat + " msaa=" + target.antiAliasing +
                " nativePriming=" + lastPortraitUsedDepthPriming +
                " restoredMode=" + lastPortraitRenderer.depthPrimingMode +
                " asset=" + AssetDatabase.GetAssetPath(portraitRendererAsset));
        }

        private static void LogReceived(string message, string stack, LogType type)
        {
            if (ending || !SessionState.GetBool(Key, false)) return;
            if ((type == LogType.Error || type == LogType.Exception || type == LogType.Assert) && pendingFailure == null)
                pendingFailure = "NATIVE_UNITY_" + type + ": " + message + "\n" + stack;
        }

        private static void ValidatePreview()
        {
            Renderer[] renderers = previewRoot.GetComponentsInChildren<Renderer>(true);
            int layer = (int)typeof(AarisMatchLoading).GetField("PreviewLayer", StaticFields).GetRawConstantValue();
            Require(layer == 2 && previewRoot.layer == layer && renderers.Length > 0 &&
                portraitCamera.cullingMask == (1 << layer), "PORTRAIT_RENDERER_OR_SHIPPED_LAYER_MASK_MISSING");
            for (int i = 0; i < renderers.Length; i++)
                Require(renderers[i].gameObject.layer == layer, "PREVIEW_RENDERER_NOT_ON_PORTRAIT_LAYER: " + renderers[i].name);
            sample.previewRendererCount = renderers.Length;
            sample.portraitLayer = layer;
            sample.allPreviewRenderersOnPortraitLayer = true;
        }

        private static void ValidateBoardedAircraft()
        {
            GameObject aircraft = Get<GameObject>(drop, "plane");
            Require(preparedAircraftId != 0 && aircraft != null && aircraft.activeInHierarchy &&
                aircraft.GetInstanceID() == preparedAircraftId, "FLIGHT_MUST_REUSE_THE_PREWARMED_AIRCRAFT");
            Require(aircraft.transform.parent == null && aircraft.scene.path == AarisMatchLoading.WorldScenePath,
                "AIRCRAFT_DID_NOT_TRANSFER_TO_ACTUAL_WORLD_SCENE");
            sample.preparedAircraftId = preparedAircraftId;
            sample.boardedAircraftId = aircraft.GetInstanceID();
        }

        private static void ValidateMatchWardrobe()
        {
            var outfit = player.GetComponentInChildren<AarisVanguardCoat>(true);
            Require(outfit != null, "MATCH_OUTFIT_MISSING");
            Material finish = outfit.GetComponent<SkinnedMeshRenderer>().sharedMaterial;
            Type wardrobe = typeof(AarisMatchLoading).Assembly.GetType("Aaris.MapReview.AarisWardrobe", true);
            Material[] cache = (Material[])wardrobe.GetField("finishes", StaticFields).GetValue(null);
            Require(PlayerPrefs.GetInt(Preference, -1) == sample.selectedColourway && finish == cache[sample.selectedColourway],
                "REAL_MATCH_RIG_DOES_NOT_SHARE_SELECTED_WARDROBE_FINISH");
            if (!Early) Require(finish == observedFinishes[2], "PREVIEW_AND_MATCH_WARDROBE_DIVERGED");
        }

        private static float TerrainClearance(Vector3 position)
        {
            Terrain[] terrains = Terrain.activeTerrains;
            for (int i = 0; i < terrains.Length; i++)
            {
                Terrain terrain = terrains[i];
                if (terrain == null || terrain.terrainData == null) continue;
                Vector3 origin = terrain.transform.position, size = terrain.terrainData.size;
                if (position.x < origin.x || position.z < origin.z || position.x > origin.x + size.x ||
                    position.z > origin.z + size.z) continue;
                return position.y - origin.y - terrain.SampleHeight(position);
            }
            throw new InvalidOperationException("FLIGHT_CAMERA_OR_PLAYER_NOT_OVER_ACTUAL_TERRAIN");
        }

        private static int CountActiveInputSystems()
        {
            int active = 0;
            var systems = Object.FindObjectsByType<UnityEngine.EventSystems.EventSystem>(FindObjectsSortMode.None);
            for (int i = 0; i < systems.Length; i++) if (systems[i].isActiveAndEnabled) active++;
            return active;
        }

        private static void PressStart()
        {
            sample.startFrame = Time.frameCount;
            Click("Start");
            Require(Get<bool>(loader, "startRequested"), "REAL_START_BUTTON_DID_NOT_REQUEST_DEPLOYMENT");
        }

        private static void Click(string name)
        {
            Canvas.ForceUpdateCanvases();
            var system = UnityEngine.EventSystems.EventSystem.current;
            Require(system != null, "LOBBY_INPUT_SYSTEM_MISSING");
            Transform target = lobby.transform.Find("Safe area/" + name);
            var button = target != null ? target.GetComponent<UnityEngine.UI.Button>() : null;
            Require(button != null && button.IsActive() && button.IsInteractable(), "LOBBY_BUTTON_NOT_INTERACTABLE: " + name);
            var rect = (RectTransform)target;
            Vector2 position = RectTransformUtility.WorldToScreenPoint(null, rect.TransformPoint(rect.rect.center));
            var pointer = new UnityEngine.EventSystems.PointerEventData(system)
                { position = position, button = UnityEngine.EventSystems.PointerEventData.InputButton.Left };
            var hits = new List<UnityEngine.EventSystems.RaycastResult>();
            system.RaycastAll(pointer, hits);
            RecordInputDiagnostic(name, button, position, hits);
            Require(hits.Count > 0 && (hits[0].gameObject == button.gameObject || hits[0].gameObject.transform.IsChildOf(button.transform)),
                "LOBBY_BUTTON_BLOCKED_OR_OUTSIDE_SAFE_AREA: " + name);
            Require(UnityEngine.EventSystems.ExecuteEvents.Execute(button.gameObject, pointer,
                UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler), "LOBBY_BUTTON_HAS_NO_CLICK_HANDLER: " + name);
            sample.realUiHitTestPassed = true;
        }

        private static void RecordInputDiagnostic(string name, UnityEngine.UI.Button button, Vector2 position,
            List<UnityEngine.EventSystems.RaycastResult> hits)
        {
            Canvas canvas = lobby.GetComponent<Canvas>();
            var rect = (RectTransform)button.transform;
            var safe = lobby.transform.Find("Safe area") as RectTransform;
            var graphic = button.targetGraphic;
            var raycaster = lobby.GetComponent<UnityEngine.UI.GraphicRaycaster>();
            var system = UnityEngine.EventSystems.EventSystem.current;
            var corners = new Vector3[4]; rect.GetWorldCorners(corners);
            var message = new System.Text.StringBuilder(1024);
            message.AppendLine("button=" + name + " frame=" + Time.frameCount + " stage=" + stage +
                " nativeGameViewFrame=" + gameViewRenderedFrame);
            message.AppendLine("screen=" + Screen.width + "x" + Screen.height + " safeArea=" + Screen.safeArea +
                " click=" + position + " insideSafeArea=" + Screen.safeArea.Contains(position));
            message.AppendLine("canvas=" + canvas.renderMode + " pixelRect=" + canvas.pixelRect +
                " scale=" + canvas.scaleFactor + " display=" + canvas.targetDisplay + " sorting=" + canvas.sortingOrder +
                " raycasterActive=" + (raycaster != null && raycaster.isActiveAndEnabled));
            message.AppendLine("rect=" + rect.rect + " anchors=" + rect.anchorMin + ".." + rect.anchorMax +
                " worldBottomLeft=" + corners[0] + " worldTopRight=" + corners[2] +
                " safeRootRect=" + (safe != null ? safe.rect.ToString() : "missing"));
            message.AppendLine("graphicDepth=" + (graphic != null ? graphic.depth : -999) +
                " raycastTarget=" + (graphic != null && graphic.raycastTarget) +
                " nativeCulled=" + (graphic != null && graphic.canvasRenderer.cull) +
                " groupBlocks=" + cover.blocksRaycasts + " groupInteractive=" + cover.interactable +
                " eventSystem=" + (system != null ? system.name : "missing") +
                " inputModule=" + (system != null && system.currentInputModule != null ? system.currentInputModule.GetType().Name : "none"));
            message.AppendLine("hitCount=" + hits.Count);
            for (int i = 0; i < hits.Count && i < 12; i++)
            {
                var hit = hits[i];
                string path = hit.gameObject != null ? hit.gameObject.name : "null";
                for (Transform parent = hit.gameObject != null ? hit.gameObject.transform.parent : null;
                    parent != null; parent = parent.parent) path = parent.name + "/" + path;
                message.AppendLine(i + ": " + path + " depth=" + hit.depth + " sorting=" + hit.sortingOrder +
                    " distance=" + hit.distance + " module=" + (hit.module != null ? hit.module.GetType().Name : "none"));
            }
            string diagnostic = message.ToString();
            sample.inputDiagnostics.Add(diagnostic);
            File.AppendAllText(Path.Combine(CaseDirectory, "input-diagnostics.txt"), diagnostic + "\n");
            WriteProgress();
        }

        private static void EnsureGameView()
        {
            if (gameView == null)
            {
                Type type = typeof(EditorWindow).Assembly.GetType("UnityEditor.GameView", true);
                gameView = EditorWindow.GetWindow(type, false, "Game", false);
                gameView.position = new Rect(0f, 0f, 1280f, 744f);
                SetNativeViewSize(ReviewSize);
            }
            if (renderGameView == null)
                renderGameView = typeof(EditorGUIUtility).GetMethod("RenderPlayModeViewCamerasInternal", StaticFields,
                    null, new[] { typeof(RenderTexture), typeof(int), typeof(Vector2), typeof(bool), typeof(bool) }, null);
            Require(renderGameView != null, "UNITY_GAMEVIEW_CAPTURE_ENTRY_UNAVAILABLE");
            if (gameFrame == null)
            {
                gameFrame = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32)
                    { name = "Lobby QA actual GameView", antiAliasing = 1 };
                gameFrame.Create();
            }
        }

        private static void SetNativeViewSize(Vector2 size)
        {
            if (gameViewTargetSize == null)
            {
                Type playView = typeof(EditorWindow).Assembly.GetType("UnityEditor.PlayModeView", true);
                gameViewTargetSize = playView.GetProperty("targetSize", InstanceFields);
                setGameViewSize = typeof(EditorWindow).GetMethod("SetPlayModeViewSize", InstanceFields);
            }
            Require(gameView != null && gameViewTargetSize != null && setGameViewSize != null,
                "NATIVE_GAMEVIEW_SIZE_API_UNAVAILABLE");
            gameViewTargetSize.SetValue(gameView, size);
            setGameViewSize.Invoke(gameView, new object[] { size });
        }

        private static void EnterReducedWorldViewport()
        {
            Require(!reducedViewportOwned && !Early && loader == null && drop != null && drop.IsFreefall &&
                matchCamera != null && matchCamera.enabled, "REDUCED_WORLD_VIEW_REQUIRES_REAL_EJECTION");
            EnsureGameView();
            originalGameViewPosition = gameView.position;
            originalGameViewTarget = (Vector2)gameViewTargetSize.GetValue(gameView);
            var view = new WorldViewport { requested = true, entered = true, requestedSize = ContinuousSize,
                originalTargetSize = originalGameViewTarget, originalWindow = originalGameViewPosition,
                cullingMask = matchCamera.cullingMask, lodBias = QualitySettings.lodBias,
                maximumLODLevel = QualitySettings.maximumLODLevel,
                activeRendererCount = Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None).Length,
                activeTerrainCount = Terrain.activeTerrains.Length };
            sample.worldViewport = view;
            reducedViewportOwned = true; // Restoration owns every mutation below.
            reducedViewportFrame = Time.frameCount;
            // Preserve the actual Editor chrome rather than assuming the
            // requested target size equals Screen.height in this Unity build.
            float chromeWidth = Mathf.Max(0f, originalGameViewPosition.width - Screen.width);
            float chromeHeight = Mathf.Max(0f, originalGameViewPosition.height - Screen.height);
            gameView.position = new Rect(originalGameViewPosition.x, originalGameViewPosition.y,
                ContinuousSize.x + chromeWidth, ContinuousSize.y + chromeHeight);
            SetNativeViewSize(ContinuousSize);
            continuousWorldFrame = new RenderTexture((int)ContinuousSize.x, (int)ContinuousSize.y, 24, RenderTextureFormat.ARGB32)
                { name = "Lobby QA continuous native world", antiAliasing = 1 };
            Require(continuousWorldFrame.Create(), "CONTINUOUS_NATIVE_WORLD_TARGET_UNAVAILABLE");
            Require(matchCamera.cullingMask == view.cullingMask && QualitySettings.lodBias == view.lodBias &&
                QualitySettings.maximumLODLevel == view.maximumLODLevel, "QA_VIEWPORT_CHANGED_CAMERA_MASK_OR_LOD_POLICY");
            WriteLiveProgress(true);
        }

        private static void PumpContinuousWorldView()
        {
            if (lastContinuousSubmission == Time.frameCount) return;
            if (reducedViewportOwned && Time.frameCount - reducedViewportFrame >= 3)
            {
                sample.worldViewport.observedScreenSize = new Vector2(Screen.width, Screen.height);
                Require(Screen.width > 0 && Screen.height > 0 && Screen.width <= 512 && Screen.height <= 320,
                    "REDUCED_NATIVE_GAMEVIEW_SIZE_NOT_APPLIED: " + Screen.width + "x" + Screen.height);
            }
            gameView.Repaint();
            bool needPixels = reducedViewportOwned && !sample.worldViewport.nativePixelsVerified;
            if (lastMainCameraEndFrame == Time.frameCount && !needPixels) return;
            lastContinuousSubmission = Time.frameCount;
            RenderTexture target = reducedViewportOwned ? continuousWorldFrame : gameFrame;
            RenderActualGameView(target, true);
            if (needPixels)
            {
                ReadPhoto(target, "continuous-world-native-control", "actual-complete-world-reduced-native-viewport", false, false);
                sample.worldViewport.nativeCameraSize = new Vector2(lastMainCameraWidth, lastMainCameraHeight);
                sample.worldViewport.nativePixelsVerified = true;
                WriteProgress();
            }
        }

        private static void RenderActualGameView(RenderTexture target = null, bool requireMainCamera = false)
        {
            if (profileABActive) profileABExcludedFrame = Time.frameCount;
            EnsureGameView();
            bool reviewSizeScope = reducedViewportOwned && target == null;
            if (target == null) target = gameFrame;
            int beforeEnds = mainCameraEndCallbacks;
            var previous = RenderTexture.active;
            try
            {
                if (reviewSizeScope) SetNativeViewSize(ReviewSize);
                Canvas.ForceUpdateCanvases();
                // Same native camera/UI entry at either pixel size. No camera
                // masks, world geometry, animation policy or simulation clock
                // changes. High-resolution capture returns to the small view
                // before the next gameplay update.
                renderGameView.Invoke(null, new object[] { target, 0, new Vector2(-100f, -100f), false, true });
                gameViewRenderedFrame = Time.frameCount;
                if (requireMainCamera)
                    Require(mainCameraEndCallbacks > beforeEnds && lastMainCameraEndFrame == Time.frameCount &&
                        lastMainCameraWidth == target.width && lastMainCameraHeight == target.height,
                        "ACTUAL_WORLD_NATIVE_RENDER_OR_TARGET_SIZE_MISSING: " + lastMainCameraWidth + "x" + lastMainCameraHeight);
            }
            finally
            {
                try
                {
                    if (reviewSizeScope) RestoreContinuousViewAfterPhoto();
                }
                finally { RenderTexture.active = previous; }
            }
        }

        private static void RestoreContinuousViewAfterPhoto()
        {
            // A target-size setter alone can leave the screen-space canvas
            // at the photograph's layout until the next native render. Put
            // both camera and UI back before any paused-world signature is
            // read. This is a direct small-target submission, not recursion;
            // the full-resolution photograph texture is never overwritten.
            if (profileABActive) profileABExcludedFrame = Time.frameCount;
            SetNativeViewSize(ContinuousSize);
            Require(continuousWorldFrame != null && continuousWorldFrame.IsCreated(),
                "CONTINUOUS_NATIVE_WORLD_RESTORE_TARGET_MISSING");
            Canvas.ForceUpdateCanvases();
            int beforeEnds = mainCameraEndCallbacks;
            renderGameView.Invoke(null, new object[]
                { continuousWorldFrame, 0, new Vector2(-100f, -100f), false, true });
            Canvas.ForceUpdateCanvases();
            gameViewRenderedFrame = Time.frameCount;
            // Failure diagnostics intentionally detach the camera observer.
            // Successful photo paths must prove a fresh restored native view.
            if (!ending && initialised && sample != null && matchCamera != null && matchCamera.enabled)
                Require(mainCameraEndCallbacks > beforeEnds && lastMainCameraEndFrame == Time.frameCount &&
                    lastMainCameraWidth == continuousWorldFrame.width && lastMainCameraHeight == continuousWorldFrame.height,
                    "ACTUAL_WORLD_NATIVE_VIEW_NOT_RESTORED_AFTER_PHOTO");
        }

        private static string RestoreWorldViewport()
        {
            var failures = new List<string>();
            if (reducedViewportOwned)
            {
                try { if (gameView != null) gameView.position = originalGameViewPosition; }
                catch (Exception error) { failures.Add("window: " + error.Message); }
                try { SetNativeViewSize(originalGameViewTarget); }
                catch (Exception error) { failures.Add("target: " + error.Message); }
                reducedViewportOwned = false;
                if (sample != null && sample.worldViewport != null)
                    sample.worldViewport.restored = failures.Count == 0;
            }
            try { if (continuousWorldFrame != null) { continuousWorldFrame.Release(); Object.DestroyImmediate(continuousWorldFrame); } }
            catch (Exception error) { failures.Add("continuous target: " + error.Message); }
            continuousWorldFrame = null;
            return failures.Count == 0 ? null : "QA_WORLD_VIEWPORT_RESTORE_FAILED: " + string.Join("; ", failures);
        }

        private static void WorldViewportBeforeReload()
        {
            if (!reducedViewportOwned && continuousWorldFrame == null) return;
            string failure = RestoreWorldViewport();
            pendingFailure = "QA_WORLD_VIEWPORT_INTERRUPTED_BY_RELOAD_OR_PLAY_EXIT\n" + failure;
            WriteProgress();
        }

        private static void WorldViewportPlayModeChanged(PlayModeStateChange state)
        { if (state == PlayModeStateChange.ExitingPlayMode) WorldViewportBeforeReload(); }

        private static void WriteLiveProgress(bool force)
        {
            if (sample == null) return;
            double now = EditorApplication.timeSinceStartup;
            string phase = drop != null ? drop.Phase.ToString() : "unavailable";
            if (!force && now < nextLiveProgress && lastLiveStage == stage && lastLiveDropPhase == phase) return;
            nextLiveProgress = now + 5d; lastLiveStage = stage; lastLiveDropPhase = phase;
            float height = drop != null ? Get<float>(drop, "sampledGroundClearance") : -1f;
            if (float.IsNaN(height) || float.IsInfinity(height)) height = -1f;
            CharacterController body = drop != null ? Get<CharacterController>(drop, "capsule") : null;
            var live = new LiveProgress { stage = stage, frame = Time.frameCount, dropPhase = phase,
                editorWallSeconds = now, realtimeSeconds = Time.realtimeSinceStartupAsDouble,
                gameTime = Time.time, unscaledTime = Time.unscaledTime, deltaTime = Time.deltaTime,
                maximumDeltaTime = Time.maximumDeltaTime, timeScale = Time.timeScale,
                cachedGroundClearance = height, playerPosition = drop != null ? drop.transform.position : Vector3.zero,
                playing = EditorApplication.isPlaying, paused = EditorApplication.isPaused,
                loaderPresent = loader != null, held = Held, capsuleEnabled = body != null && body.enabled,
                mainCameraEnabled = matchCamera != null && matchCamera.enabled, reducedViewport = reducedViewportOwned,
                screenWidth = Screen.width, screenHeight = Screen.height, nativeCameraEnds = mainCameraEndCallbacks,
                lastNativeFrame = lastMainCameraEndFrame, lastNativeEndWallSeconds = lastMainCameraEndWall,
                nativeCameraWidth = lastMainCameraWidth, nativeCameraHeight = lastMainCameraHeight };
            // A single overwritten file stays bounded even during a stalled
            // simulation. No ground probe, actor update or render is performed.
            File.WriteAllText(Path.Combine(CaseDirectory, "live-progress.json"), JsonUtility.ToJson(live, true));
        }

        private static void CapturePortrait(string label)
        {
            Require(portraitCamera != null && portraitRenderedFrame >= stageFrame,
                "PORTRAIT_CAPTURE_MUST_FOLLOW_REAL_CAMERA_RENDER");
            RenderTexture texture = Get<RenderTexture>(loader, "previewTexture");
            ValidatePortraitRendererRestored(true);
            ReadPhoto(texture, label, "production-lobby-portrait-rendertexture", true, false);
        }

        private static void CaptureGameView(string label, bool menu)
        {
            RenderActualGameView(null, !menu && matchCamera != null && matchCamera.enabled);
            ReadPhoto(gameFrame, label, "actual-gameview-native-camera-and-overlay-ui-render", false, menu);
        }

        private static void ReadPhoto(RenderTexture source, string label, string origin, bool portrait, bool menu,
            bool expectBlank = false, bool validateImage = true)
        {
            Require(source != null && source.IsCreated(), "NATIVE_CAPTURE_TEXTURE_MISSING");
            var pixels = new Texture2D(source.width, source.height, TextureFormat.RGB24, false);
            var previous = RenderTexture.active;
            try
            {
                RenderTexture.active = source;
                pixels.ReadPixels(new Rect(0f, 0f, source.width, source.height), 0, 0);
                pixels.Apply(false, false);
                Color32[] colours = pixels.GetPixels32();
                Color32 background = colours[source.width + 1];
                int visible = 0, magenta = 0, accent = 0;
                for (int i = 0; i < colours.Length; i++)
                {
                    Color32 c = colours[i];
                    if (c.r > 220 && c.b > 220 && c.g < 50) magenta++;
                    if (Math.Abs(c.r - background.r) + Math.Abs(c.g - background.g) + Math.Abs(c.b - background.b) > 35) visible++;
                    if (c.g > 130 && c.r > 80 && c.g > c.r * 1.05f && c.b < c.g * .90f) accent++;
                }
                File.WriteAllBytes(Path.Combine(CaseDirectory, label + ".png"), pixels.EncodeToPNG());
                var photo = new Photo { file = Path.GetFileName(CaseDirectory) + "/" + label + ".png",
                    source = origin, frame = Time.frameCount, width = source.width, height = source.height,
                    visiblePixels = visible, errorMagentaPixels = magenta };
                if (sample != null) sample.photos.Add(photo);
                else if (report != null) report.failurePhotos.Add(photo);
                if (validateImage)
                {
                    if (expectBlank) Require(visible < colours.Length / 1000, "NATIVE_EXCLUDED_PORTRAIT_CONTROL_IS_NOT_BLANK");
                    else Require(visible > colours.Length / (portrait ? 100 : 40), "NATIVE_CAPTURE_IS_BLANK: " + label);
                    Require(magenta < 20, "NATIVE_CAPTURE_CONTAINS_ERROR_MAGENTA: " + label);
                    if (menu) Require(accent > 1200, "ACTUAL_GAMEVIEW_CAPTURE_MISSED_LOBBY_UI: " + label);
                }
            }
            finally { RenderTexture.active = previous; Object.DestroyImmediate(pixels); }
            WriteProgress();
        }

        private static void RecordTransition(string phase)
        {
            sample.transitions.Add(new Transition { frame = Time.frameCount, phase = phase,
                held = Held, ready = Ready, cameraEnabled = matchCamera != null && matchCamera.enabled,
                coverPresent = cover != null, coverAlpha = cover != null ? cover.alpha : 0f,
                flightProgress = drop != null ? Get<float>(drop, "flightProgress") : 0f });
            WriteLiveProgress(true);
        }

        private static void WriteProgress()
        {
            if (report != null) File.WriteAllText(Path.Combine(Output, "report.json"), JsonUtility.ToJson(report, true));
        }

        private static void CompleteCase()
        {
            Require(string.IsNullOrEmpty(pendingFailure), pendingFailure);
            ValidatePortraitRendererRestored(false);
            Require(sample.portraitUnprimedNativeFrames > 0 && sample.portraitRendererRestored &&
                sample.portraitRendererAssetUnchanged, "PORTRAIT_NATIVE_SCOPE_COVERAGE_INCOMPLETE");
            if (!Early && ProfileABRequested)
                Require(sample.profileAB != null && sample.profileAB.status == "PASS_MEASUREMENT" &&
                    sample.profileAB.comparable && sample.profileAB.restoredTargetProfile && sample.profileAB.restoredTimeScale,
                    "REQUESTED_PROFILE_AB_MEASUREMENT_INCOMPLETE");
            if (Environment.GetEnvironmentVariable("AARIS_LOBBY_QA_RENDER_PROFILE") == "adreno610")
                Require(sample.renderProfile != null && sample.renderProfile.applied,
                    "REQUESTED_TARGET_RENDER_PROFILE_WAS_NOT_OBSERVED");
            Require(sample.noGroundCameraExposure && sample.nativePreviewRetiredBeforeReveal &&
                sample.eventSystemSurvivedDeparture && sample.wardrobeMatchesFlight, "HANDOFF_COVERAGE_INCOMPLETE");
            if (Early) Require(sample.requestedBeforeReady, "EARLY_START_COVERAGE_INCOMPLETE");
            else Require(sample.requestedAfterReady && sample.allPreviewRenderersOnPortraitLayer && sample.portraitCullingNegativeControl &&
                sample.threeCachedFinishes && sample.flightStayedHeld && sample.freefallCaptured &&
                sample.naturalLanding && sample.wardrobeMatchesLanding,
                "LATE_START_OR_NATURAL_LANDING_COVERAGE_INCOMPLETE");
            if (Early) { Finish(true, null); return; }
            string restorationFailure = ReleaseCapture();
            Require(string.IsNullOrEmpty(restorationFailure), restorationFailure);
            if (ReducedWorldViewRequested)
                Require(sample.worldViewport != null && sample.worldViewport.entered && sample.worldViewport.nativePixelsVerified &&
                    sample.worldViewport.restored, "REQUESTED_REDUCED_WORLD_VIEW_NATIVE_COVERAGE_INCOMPLETE");
            Require(string.IsNullOrEmpty(pendingFailure), pendingFailure);
            sample.status = "PASS";
            WriteProgress();
            ending = true;
            DetachHooks();
            SessionState.SetBool(Key + ".NextCase", true);
            EditorApplication.isPlaying = false;
        }

        private static void Finish(bool passed, string reason)
        {
            if (ending) return;
            if (!passed && profileABActive && sample != null && sample.profileAB != null)
            { sample.profileAB.status = "INVALID"; sample.profileAB.error = reason; }
            ending = true;
            DetachHooks();
            if (report == null && File.Exists(Path.Combine(Output, "report.json")))
                report = JsonUtility.FromJson<Report>(File.ReadAllText(Path.Combine(Output, "report.json")));
            if (!passed && EditorApplication.isPlaying)
            {
                try
                {
                    Directory.CreateDirectory(CaseDirectory);
                    RenderActualGameView();
                    // Preserve even a blank/error image as evidence of the
                    // failure. It never contributes to a successful gate.
                    ReadPhoto(gameFrame, "failure-gameview", "failure-diagnostic-actual-native-gameview",
                        false, false, false, false);
                }
                catch (Exception error)
                { if (report != null) report.failureCaptureError = error.ToString(); }
            }
            string restorationFailure = ReleaseCapture();
            if (!string.IsNullOrEmpty(restorationFailure))
            { passed = false; reason = (reason ?? "") + "\n" + restorationFailure; }
            if (report == null && File.Exists(Path.Combine(Output, "report.json")))
                report = JsonUtility.FromJson<Report>(File.ReadAllText(Path.Combine(Output, "report.json")));
            if (report != null)
            {
                report.status = passed ? "PASS" : "FAIL";
                report.reason = reason;
                if (sample != null) { sample.status = passed ? "PASS" : "FAIL"; sample.reason = reason; }
                WriteProgress();
            }
            File.WriteAllText(Path.Combine(Output, "result.txt"),
                (passed ? "AARIS_LOBBY_PLAY_QA_PASS" : "AARIS_LOBBY_PLAY_QA_FAIL") + "\n" + reason +
                "\nSCOPE=actual-launch-lobby-wardrobe-held-flight-and-native-handoff\nANDROID_PERFORMANCE=NOT_MEASURED\n");
            SessionState.SetInt(Key + ".Exit", passed ? 0 : 1);
            SessionState.SetBool(Key + ".Ending", true);
            EditorApplication.isPlaying = false;
        }

        private static string ReleaseCapture()
        {
            string profileABFailure = RestoreProfileAB();
            string viewportFailure = RestoreWorldViewport();
            if (!string.IsNullOrEmpty(viewportFailure)) profileABFailure = (profileABFailure ?? "") + "\n" + viewportFailure;
            CleanupNaturalMatch();
            if (gameFrame != null) { gameFrame.Release(); Object.DestroyImmediate(gameFrame); gameFrame = null; }
            string profileFailure = RestoreQaRenderProfile();
            return string.IsNullOrEmpty(profileABFailure) ? profileFailure : profileABFailure + "\n" + profileFailure;
        }

        private static void RestorePreferencesAndEditor()
        {
            if (SessionState.GetBool(Key + ".HadPreference", false))
                PlayerPrefs.SetInt(Preference, SessionState.GetInt(Key + ".OriginalPreference", 0));
            else PlayerPrefs.DeleteKey(Preference);
            PlayerPrefs.Save();
            ShaderUtil.allowAsyncCompilation = SessionState.GetBool(Key + ".AsyncShaders", true);
        }

        private static T Get<T>(object value, string field)
        {
            var found = value.GetType().GetField(field, InstanceFields);
            if (found == null) throw new MissingFieldException(value.GetType().FullName, field);
            return (T)found.GetValue(value);
        }

        private static void Require(bool condition, string reason)
        { if (!condition) throw new InvalidOperationException(reason ?? "UNKNOWN_LOBBY_QA_FAILURE"); }
    }
}
