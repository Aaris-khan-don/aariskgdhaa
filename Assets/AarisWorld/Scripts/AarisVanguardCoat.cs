using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Aaris.MapReview
{
    /// <summary>A complete fitted outfit, with four articulated coat panels and no cloth simulation.</summary>
    [DisallowMultipleComponent, DefaultExecutionOrder(230)]
    public sealed class AarisVanguardCoat : MonoBehaviour
    {
        const int Hips=0, Spine=1, Chest=2, Neck=3;
        const int LeftArm=4, LeftForearm=5, LeftHand=6, RightArm=7, RightForearm=8, RightHand=9;
        const int LeftThigh=10, LeftShin=11, LeftFoot=12, LeftToe=13;
        const int RightThigh=14, RightShin=15, RightFoot=16, RightToe=17;
        const int FirstTail=18;
        const int CollarHead=26;
        const int Navy=0, Obsidian=1, Silver=2, Crimson=3, NavyInset=4, Gold=5, Stitch=6, Leather=7;
        static Material sharedFinish;
        Transform actor, hips, chest, leftFoot, rightFoot;
        Transform[] bones;
        readonly Transform[] tailRoots=new Transform[4], tailTips=new Transform[4];
        readonly Vector3[] tailAnchors=new Vector3[4];
        // Either corner of a panel can be uphill during kneeling.
        // The centre of the curved hem can also lead both edges.
        struct SeamSample
        {
            public Vector3 root, tip;
            public float tipWeight;
        }
        const int SamplesPerPanel = 9;
        readonly SeamSample[] hemSamples = new SeamSample[4 * SamplesPerPanel];
        // The front panels can touch halfway up the coat while the hem
        // stays clear. These rows are weighted mostly to the panel root.
        const int FrontSamples = 6;
        readonly SeamSample[] frontSamples = new SeamSample[2 * FrontSamples];

        struct StepSupport
        {
            public Vector3 point, normal;
            public AarisContactTile tile;
            public int frame;
        }
        StepSupport leftStep, rightStep;

        // The foot solver runs before the coat. Keep each side separate on
        // steps and discard missed contacts instead of reusing an old floor.
        internal void SetStepSupport(bool left, Vector3 point, Vector3 normal, AarisContactTile tile)
        {
            var step = new StepSupport { point=point, normal=normal, tile=tile, frame=Time.frameCount };
            if (left) leftStep=step;
            else rightStep=step;
        }

        readonly float[] panelLengths=new float[4];
        readonly List<Mesh> ownedMeshes=new List<Mesh>(3);
        readonly List<SkinnedMeshRenderer> hiddenSources=new List<SkinnedMeshRenderer>(5);
        readonly List<SkinnedMeshRenderer> gloves = new List<SkinnedMeshRenderer>(2);
        List<Vector2> originalUV, previewUV;
        int jacketIndices, coatIndices;
        internal AarisOutfit Equipped { get; private set; }
        CharacterController controller;
        AarisBattleActions actions;
        AarisCharacterVisual pose;
        Mesh garmentMesh;
        SkinnedMeshRenderer skin;
        float tailLength,lastYaw,turnLag,speedBlend,crouchBlend,proneBlend;
        Vector3 lastPosition;
        bool historyReady;

        internal static AarisVanguardCoat Attach(Animator animator, Transform player)
        {
            if(animator==null || !animator.isHuman || player==null ||
                animator.GetComponentInChildren<AarisVanguardCoat>(true)!=null || FinishMaterial()==null) return null;
            var root=new GameObject("Vanguard Tailored Hero Outfit");
            root.layer=player.gameObject.layer;
            root.transform.SetParent(animator.transform,false);
            root.transform.SetPositionAndRotation(player.position,player.rotation);
            Vector3 inherited=root.transform.lossyScale;
            root.transform.localScale=new Vector3(1f/Mathf.Max(.0001f,Mathf.Abs(inherited.x)),
                1f/Mathf.Max(.0001f,Mathf.Abs(inherited.y)),1f/Mathf.Max(.0001f,Mathf.Abs(inherited.z)));
            var outfit=root.AddComponent<AarisVanguardCoat>();
            outfit.Equipped = AarisOutfits.Current;
            if(!outfit.Build(animator,player)) { Destroy(root); return null; }
            outfit.ReplaceUniform(animator);
            outfit.SetVisibility();
            return outfit;
        }

        // The original uniform includes its own gloves. Toggle the complete
        // sets together, leaving the head and all attachments untouched.
        void SetVisibility()
        {
            bool uniform = Equipped == AarisOutfit.Ranger;
            skin.enabled = !uniform;
            foreach (var original in hiddenSources) original.enabled = uniform;
            foreach (var glove in gloves) glove.enabled = !uniform;
            enabled = !uniform && Equipped != AarisOutfit.Firebrand;
        }

        internal void Preview(AarisOutfit choice)
        {
            if (originalUV == null || Equipped == choice) return;
            Equipped = choice;
            if (choice != AarisOutfit.Ranger)
            {
                // All cloth tiles have the same UV scale. Offset only the
                // selected tiles, preserving the authored tangents and PBR maps.
                for (int i = 0; i < originalUV.Count; i++)
                    previewUV[i] = Fabric(originalUV[i], choice);
                garmentMesh.SetUVs(0, previewUV);
                var part = garmentMesh.GetSubMesh(0);
                part.indexCount = choice == AarisOutfit.Firebrand ? jacketIndices : coatIndices;
                garmentMesh.SetSubMesh(0, part, MeshUpdateFlags.DontRecalculateBounds);
            }
            SetVisibility();
        }

        static Vector2 Fabric(Vector2 uv, AarisOutfit choice)
        {
            int tile = (int)(uv.x * 4f) + 4 * (int)(uv.y * 2f);
            int target = tile;
            if (choice == AarisOutfit.Firebrand)
                target = tile == Navy ? Crimson : tile == Crimson ? Gold :
                    tile == NavyInset ? Leather : tile;
            else if (choice == AarisOutfit.Frostline)
                target = tile == Navy ? Silver : tile == Crimson ? Navy :
                    tile == Silver ? Gold : tile;
            return uv + new Vector2(((target % 4) - (tile % 4)) * .25f,
                ((target / 4) - (tile / 4)) * .5f);
        }

        bool Build(Animator animator,Transform player)
        {
            pose=player.GetComponent<AarisCharacterVisual>();
            actor=player; controller=player.GetComponent<CharacterController>(); actions=player.GetComponent<AarisBattleActions>();
            HumanBodyBones[] ids={HumanBodyBones.Hips,HumanBodyBones.Spine,HumanBodyBones.Chest,HumanBodyBones.Neck,
                HumanBodyBones.LeftUpperArm,HumanBodyBones.LeftLowerArm,HumanBodyBones.LeftHand,
                HumanBodyBones.RightUpperArm,HumanBodyBones.RightLowerArm,HumanBodyBones.RightHand,
                HumanBodyBones.LeftUpperLeg,HumanBodyBones.LeftLowerLeg,HumanBodyBones.LeftFoot,HumanBodyBones.LeftToes,
                HumanBodyBones.RightUpperLeg,HumanBodyBones.RightLowerLeg,HumanBodyBones.RightFoot,HumanBodyBones.RightToes};
            bones=new Transform[27];
            for(int i=0;i<ids.Length;i++) { bones[i]=animator.GetBoneTransform(ids[i]); if(bones[i]==null) return false; }
            bones[CollarHead]=animator.GetBoneTransform(HumanBodyBones.Head);
            if(bones[CollarHead]==null)return false;
            hips=bones[Hips]; chest=bones[Chest]; leftFoot=bones[LeftFoot]; rightFoot=bones[RightFoot];
            // Preserve the original Chest landmark for construction and the
            // existing tail controller. Only the skin palette follows the
            // actual upper torso branch beneath the neck and shoulders.
            Transform upperChest=animator.GetBoneTransform(HumanBodyBones.UpperChest);
            if(upperChest!=null)bones[Chest]=upperChest;
            Vector3 hp=Local(hips.position), cp=Local(chest.position), np=Local(bones[Neck].position);
            Vector3 la=Local(bones[LeftArm].position),ra=Local(bones[RightArm].position);
            float waist=hp.y+.043f;
            float knee=(Local(bones[LeftShin].position).y+Local(bones[RightShin].position).y)*.5f;
            tailLength=Mathf.Clamp(waist-knee+.025f,.46f,.57f);
            Vector3 wc=new Vector3(hp.x,waist,hp.z);
            for(int i=0;i<4;i++)
            {
                bool left=(i&1)==0, front=i<2;
                panelLengths[i]=tailLength*(front?.93f:1f);
                Vector3 anchor=wc+new Vector3(left?-.100f:.100f,0f,front?.070f:-.070f);
                tailRoots[i]=MakeBone("Coat "+(front?"Front ":"Back ")+(left?"L":"R"),World(anchor),actor.rotation);
                tailTips[i]=MakeTip("Flexible hem",tailRoots[i],panelLengths[i]*.53f);
                tailAnchors[i]=hips.InverseTransformPoint(tailRoots[i].position);
                SeamSample Sample(float u, float v)
                {
                    Vector3 seam=World(PanelPoint(wc,i,u,v));
                    BoneWeight weights=TailWeight(v,0,1);
                    return new SeamSample {
                        root=tailRoots[i].InverseTransformPoint(seam),
                        tip=tailTips[i].InverseTransformPoint(seam),
                        tipWeight=weights.boneIndex0==1 ? weights.weight0 : weights.weight1
                    };
                }
                for(int row=0;row<3;row++)
                {
                    for(int col=0;col<3;col++)
                        hemSamples[i*SamplesPerPanel+row*3+col]=Sample(col*.5f,1f-row/9f);
                    if(!front) continue;
                    float v=(4+row)/9f;
                    frontSamples[i*FrontSamples+row*2]=Sample(0f,v);
                    frontSamples[i*FrontSamples+row*2+1]=Sample(.3f,v);
                }
                bones[FirstTail+i*2]=tailRoots[i]; bones[FirstTail+i*2+1]=tailTips[i];
            }
            var mesh=new Tailoring(this);
            // A new fitted silhouette replaces the original cargo suit, sleeves and knee pads.
            float span=Mathf.Max(.30f,np.y-waist);
            float halfShoulder=Mathf.Clamp(Mathf.Abs(la.x-ra.x)*.5f+.018f,.197f,.233f);
            float[] heights={0f,.10f,.25f,.43f,.62f,.78f,.89f,.95f,1f};
            float[] xr={.164f,.160f,.169f,.187f,.207f,halfShoulder,halfShoulder,halfShoulder*.94f,.083f};
            float[] zr={.116f,.112f,.119f,.130f,.139f,.142f,.135f,.113f,.084f};
            Vector3[] centres=new Vector3[heights.Length];
            BoneWeight[] ws=new BoneWeight[heights.Length];
            for(int i=0;i<heights.Length;i++)
            {
                float t=heights[i]; centres[i]=new Vector3(Mathf.Lerp(hp.x,np.x,t),waist+span*t,Mathf.Lerp(hp.z,np.z,t));
                ws[i]=t<.32f?Weight(Hips,Spine,t/.32f):t<.72f?Weight(Spine,Chest,(t-.32f)/.40f):Weight(Chest);
            }
            const int segments=28;
            for(int r=0;r<heights.Length-1;r++) for(int s=0;s<segments;s++)
            {
                float a=Mathf.Lerp(17f,343f,s/(float)segments),b=Mathf.Lerp(17f,343f,(s+1f)/segments);
                int finish=s==0||s==segments-1?Obsidian:(s==5||s==22?NavyInset:Navy);
                mesh.ShellQuad(centres[r],xr[r],zr[r],centres[r+1],xr[r+1],zr[r+1],a,b,ws[r],ws[r+1],finish);
            }
            // Continuous high-neck inner jacket; nothing from the army chest remains exposed.
            for(int r=0;r<heights.Length-1;r++)
                mesh.ShellQuad(centres[r],xr[r]-.006f,zr[r]-.006f,centres[r+1],xr[r+1]-.006f,zr[r+1]-.006f,
                    -22f,22f,ws[r],ws[r+1],Obsidian,8);
            // A single straight zipper and flat lapels cut through the convex
            // chest at rest. Follow each fitted ring with the same skin weights
            // as the coat so the trim stays on the fabric when the torso turns.
            for (int r = 0; r < heights.Length - 1; r++)
            {
                mesh.ShellQuad(centres[r], xr[r]-.003f, zr[r]-.003f,
                    centres[r+1], xr[r+1]-.003f, zr[r+1]-.003f,
                    -1.1f, 1.1f, ws[r], ws[r+1], Silver);
                for (int side = -1; side <= 1; side += 2)
                {
                    float edge = side * 28f;
                    mesh.ShellQuad(centres[r], xr[r]+.002f, zr[r]+.002f,
                        centres[r+1], xr[r+1]+.002f, zr[r+1]+.002f,
                        edge-1.35f, edge+1.35f, ws[r], ws[r+1], Crimson);
                }
            }
            if(!BuildFittedNeckline(mesh,animator,Vector3.Lerp(centres[7],centres[8],.75f),
                Mathf.Lerp(xr[7],xr[8],.75f),Mathf.Lerp(zr[7],zr[8],.75f)))
            {
                // Preserve a bounded fallback for an unavailable/unreadable
                // replacement head. The bundled scan uses the measured path.
                Vector3 collarBase=np+new Vector3(0,-.024f,-.004f);
                Vector3 collarTop=collarBase+Vector3.up*.068f;
                for(int s=0;s<20;s++)
                {
                    float a=Mathf.Lerp(45f,315f,s/20f),b=Mathf.Lerp(45f,315f,(s+1)/20f);
                    mesh.ShellQuad(collarBase,.082f,.087f,collarTop,.093f,.093f,a,b,Weight(Chest,Neck,.3f),Weight(Neck),Obsidian);
                    mesh.ShellQuad(collarTop-Vector3.up*.0035f,.094f,.094f,collarTop,.094f,.094f,a,b,Weight(Neck),Weight(Neck),Silver);
                }
                mesh.ShellQuad(np+new Vector3(0,-.040f,-.002f),.081f,.083f,
                    np+new Vector3(0,.010f,-.002f),.078f,.080f,0,360,
                    Weight(Chest,Neck,.75f),Weight(Neck),Obsidian,28);
#if UNITY_EDITOR
                Debug.LogWarning("HERO_COLLAR measured neckline unavailable; bounded fallback used",this);
#endif
            }
            for(int s=0;s<32;s++)
                mesh.ShellQuad(wc+Vector3.up*.012f,.166f,.119f,wc+Vector3.up*.052f,.164f,.118f,
                    s*11.25f,(s+1)*11.25f,Weight(Hips),Weight(Hips),Leather);
            mesh.PlateLocal(wc+new Vector3(0,.031f,.122f),.055f,.033f,Weight(Hips),Silver);
            mesh.PlateLocal(wc+new Vector3(0,.031f,.124f),.034f,.018f,Weight(Hips),Obsidian);
            BuildSleeve(mesh,LeftArm,LeftForearm,LeftHand); BuildSleeve(mesh,RightArm,RightForearm,RightHand);
            BuildPants(mesh,LeftThigh,LeftShin,LeftFoot); BuildPants(mesh,RightThigh,RightShin,RightFoot);
            // A closed, rounded seat blends the two proximal leg caps. The
            // former open conical strip exposed a horizontal cut behind the
            // thigh in a deep crouch. Keep this volume close to the pelvis.
            float[] seatY={-.205f,-.190f,-.155f,-.105f,-.035f,.025f,.058f};
            float[] seatX={.002f,.045f,.105f,.137f,.151f,.157f,.157f};
            float[] seatZ={.002f,.040f,.075f,.094f,.107f,.109f,.109f};
            for(int row=0;row<seatY.Length-1;row++)
                mesh.ShellQuad(hp+Vector3.up*seatY[row],seatX[row],seatZ[row],
                    hp+Vector3.up*seatY[row+1],seatX[row+1],seatZ[row+1],0f,360f,
                    Weight(Hips),Weight(Hips),Obsidian,32);
            Vector3 seatPole=World(hp+Vector3.up*(seatY[0]-.0003f));
            for(int segment=0;segment<32;segment++)
            {
                float a=segment*Mathf.PI*2f/32f,b=(segment+1)*Mathf.PI*2f/32f;
                Vector3 edgeA=World(hp+new Vector3(Mathf.Sin(a)*seatX[0],seatY[0],Mathf.Cos(a)*seatZ[0]));
                Vector3 edgeB=World(hp+new Vector3(Mathf.Sin(b)*seatX[0],seatY[0],Mathf.Cos(b)*seatZ[0]));
                mesh.TriangleWorld(seatPole,edgeA,edgeB,-actor.up,Weight(Hips),Obsidian);
            }
            BuildBoot(mesh,LeftShin,LeftFoot,LeftToe); BuildBoot(mesh,RightShin,RightFoot,RightToe);
            // Small upper-back chevron, all within the same opaque atlas draw.
            Vector3 badge=new Vector3(cp.x,waist+span*.75f,cp.z-.146f);
            mesh.RibbonLocal(badge+new Vector3(-.040f,.015f,0),badge+new Vector3(0,-.018f,-.002f),.004f,Weight(Chest),Weight(Chest),Silver);
            mesh.RibbonLocal(badge+new Vector3(.040f,.015f,0),badge+new Vector3(0,-.018f,-.002f),.004f,Weight(Chest),Weight(Chest),Silver);
            // The waist jacket ends at the belt. Append all four moving
            // panels last so the preview can change cut on the same skin.
            bool preview = pose != null && pose.IsLobbyPreview;
            jacketIndices = mesh.IndexCount;
            if (preview || Equipped != AarisOutfit.Firebrand)
                for(int i=0;i<4;i++) BuildPanel(mesh,wc,i);
            coatIndices = mesh.IndexCount;
            garmentMesh=mesh.Finish(bones); ownedMeshes.Add(garmentMesh);
            if (preview && Equipped == AarisOutfit.Firebrand)
            {
                var part = garmentMesh.GetSubMesh(0);
                part.indexCount = jacketIndices;
                garmentMesh.SetSubMesh(0, part, MeshUpdateFlags.DontRecalculateBounds);
            }
            skin=gameObject.AddComponent<SkinnedMeshRenderer>(); skin.sharedMesh=garmentMesh; skin.bones=bones; skin.rootBone=actor;
            skin.sharedMaterial=FinishMaterial(); skin.quality=SkinQuality.Bone2; skin.updateWhenOffscreen=false;
            skin.shadowCastingMode=ShadowCastingMode.On; skin.receiveShadows=true; skin.lightProbeUsage=LightProbeUsage.BlendProbes;
            skin.localBounds=AarisCharacterVisual.PlayerPoseBounds(controller);
            var inventory=actor.GetComponent<AarisWeaponInventory>();
            if(inventory!=null)
            {
                // Exact vertices from the authored torso shell, with the same
                // palette as the garment. A rigid back mount can follow these
                // 45 points without baking or reading a mesh during animation.
                const int columns=5;
                var backPoints=new Vector3[heights.Length*columns];
                var backWeights=new BoneWeight[backPoints.Length];
                for(int row=0;row<heights.Length;row++) for(int col=0;col<columns;col++)
                {
                    float angle=Mathf.Lerp(17f,343f,(12f+col)/segments)*Mathf.Deg2Rad;
                    int index=row*columns+col;
                    backPoints[index]=World(centres[row]+new Vector3(Mathf.Sin(angle)*xr[row],0,Mathf.Cos(angle)*zr[row]));
                    backWeights[index]=ws[row];
                }
                inventory.RegisterBackGarmentSurface(bones,backPoints,backWeights,
                    2,6*columns+2,6*columns,6*columns+4);
            }
            return true;
        }

        void BuildSleeve(Tailoring mesh,int upper,int lower,int hand)
        {
            Vector3 shoulder=bones[upper].position,elbow=bones[lower].position,wrist=bones[hand].position;
            float[] t={-.07f,-.025f,.045f,.13f,.25f,.40f,.55f,.73f,.88f,.99f,1.10f,1.28f,1.48f,1.68f,1.86f,1.99f,2.05f};
            float[] radii={.002f,.038f,.063f,.075f,.075f,.071f,.065f,.060f,.057f,.057f,.059f,.060f,.057f,.050f,.046f,.044f,.045f};
            for(int r=0;r<t.Length-1;r++)
            {
                Vector3 a=LimbPoint(shoulder,elbow,wrist,t[r]),b=LimbPoint(shoulder,elbow,wrist,t[r+1]);
                BoneWeight wa=LimbWeight(upper,lower,t[r]),wb=LimbWeight(upper,lower,t[r+1]);
                // A small flexible overlap covers the retained glove opening
                // after discarding the army suit's angular wrist armour.
                if(t[r]>1.99f) wa=Weight(lower,hand,Mathf.InverseLerp(1.99f,2.05f,t[r])*.25f);
                if(t[r+1]>1.99f) wb=Weight(lower,hand,Mathf.InverseLerp(1.99f,2.05f,t[r+1])*.25f);
                int finish=r>=13?Leather:Navy;
                Tube(mesh,a,b,radii[r],radii[r]*.92f,radii[r+1],radii[r+1]*.92f,wa,wb,finish,18,LimbAxis(shoulder,elbow,wrist,t[r]),LimbAxis(shoulder,elbow,wrist,t[r+1]));
                if(r==13) Tube(mesh,Vector3.Lerp(a,b,.08f),Vector3.Lerp(a,b,.20f),radii[r]+.001f,radii[r]*.92f+.001f,radii[r]+.001f,radii[r]*.92f+.001f,wa,wa,Silver,18);
            }
        }

        void BuildPants(Tailoring mesh,int upper,int lower,int foot)
        {
            Vector3 hip=bones[upper].position,knee=bones[lower].position,ankle=bones[foot].position;
            // Rounded, blended hip caps stay inside the seat through a deep
            // squat; an open proximal tube exposed a flat cut behind the thigh.
            float[] t={-.22f,-.15f,-.07f,.08f,.24f,.43f,.64f,.82f,.96f,1.07f,1.24f,1.44f,1.64f,1.83f,1.98f};
            // Keep the proximal thigh inside the fitted hip panels. The old
            // lateral radius crossed a moving front panel by up to 23 mm;
            // a smaller depth radius could not correct that side penetration.
            float[] rx={.004f,.045f,.059f,.060f,.071f,.076f,.070f,.062f,.058f,.059f,.063f,.061f,.055f,.048f,.044f};
            float[] rz={.005f,.070f,.086f,.089f,.089f,.087f,.078f,.068f,.063f,.065f,.071f,.069f,.060f,.052f,.047f};
            for(int r=0;r<t.Length-1;r++)
            {
                Vector3 a=LimbPoint(hip,knee,ankle,t[r]),b=LimbPoint(hip,knee,ankle,t[r+1]);
                BoneWeight wa=LimbWeight(upper,lower,t[r]),wb=LimbWeight(upper,lower,t[r+1]);
                if(t[r]<.08f) wa=Weight(Hips,upper,Mathf.SmoothStep(0f,1f,Mathf.InverseLerp(-.22f,.08f,t[r])));
                if(t[r+1]<.08f) wb=Weight(Hips,upper,Mathf.SmoothStep(0f,1f,Mathf.InverseLerp(-.22f,.08f,t[r+1])));
                Tube(mesh,a,b,rx[r],rz[r],rx[r+1],rz[r+1],wa,wb,Obsidian,20,LimbAxis(hip,knee,ankle,t[r]),LimbAxis(hip,knee,ankle,t[r+1]));
                Vector3 outward=actor.right*(upper==LeftThigh?-1f:1f);
                mesh.RibbonWorld(a+outward*(rx[r]+.001f),b+outward*(rx[r+1]+.001f),outward,.003f,wa,wb,NavyInset);
            }
        }

        static Vector3 LimbPoint(Vector3 upper,Vector3 joint,Vector3 end,float t)
        { return t<=1f?Vector3.LerpUnclamped(upper,joint,t):Vector3.LerpUnclamped(joint,end,t-1f); }
        static Vector3 LimbAxis(Vector3 upper,Vector3 joint,Vector3 end,float t)
        { return Vector3.Slerp((joint-upper).normalized,(end-joint).normalized,Mathf.SmoothStep(0,1,Mathf.InverseLerp(.80f,1.20f,t))).normalized; }
        static BoneWeight LimbWeight(int upper,int lower,float t)
        { return Weight(upper,lower,Mathf.SmoothStep(0f,1f,Mathf.InverseLerp(.77f,1.20f,t))); }

        void Tube(Tailoring mesh,Vector3 a,Vector3 b,float ax,float az,float bx,float bz,BoneWeight wa,BoneWeight wb,int finish,int sides,Vector3 axisA=default(Vector3),Vector3 axisB=default(Vector3))
        {
            Vector3 axis=axisA.sqrMagnitude>.5f?axisA:(b-a).normalized;
            Vector3 right=Vector3.Cross(axis,actor.forward).normalized;
            if(right.sqrMagnitude<.5f) right=actor.right;
            Vector3 front=Vector3.Cross(right,axis).normalized;
            if(Vector3.Dot(front,actor.forward)<0f) { front=-front;right=-right; }
            Vector3 axis2=axisB.sqrMagnitude>.5f?axisB:axis;
            Vector3 right2=Vector3.Cross(axis2,actor.forward).normalized;
            if(right2.sqrMagnitude<.5f)right2=actor.right;
            Vector3 front2=Vector3.Cross(right2,axis2).normalized;
            if(Vector3.Dot(front2,actor.forward)<0f){front2=-front2;right2=-right2;}
            for(int s=0;s<sides;s++)
            {
                float u=s*Mathf.PI*2f/sides,v=(s+1)*Mathf.PI*2f/sides;
                Vector3 radialU=right*Mathf.Cos(u)/ax+front*Mathf.Sin(u)/az;
                Vector3 radialV=right*Mathf.Cos(v)/ax+front*Mathf.Sin(v)/az;
                Vector3 alongU=b-a+right2*(Mathf.Cos(u)*bx)+front2*(Mathf.Sin(u)*bz)-right*(Mathf.Cos(u)*ax)-front*(Mathf.Sin(u)*az);
                Vector3 alongV=b-a+right2*(Mathf.Cos(v)*bx)+front2*(Mathf.Sin(v)*bz)-right*(Mathf.Cos(v)*ax)-front*(Mathf.Sin(v)*az);
                Vector3 na=SurfaceNormal(-right*Mathf.Sin(u)*ax+front*Mathf.Cos(u)*az,alongU,radialU);
                Vector3 nb=SurfaceNormal(-right*Mathf.Sin(v)*ax+front*Mathf.Cos(v)*az,alongV,radialV);
                Vector3 nc=SurfaceNormal(-right2*Mathf.Sin(v)*bx+front2*Mathf.Cos(v)*bz,alongV,radialV);
                Vector3 nd=SurfaceNormal(-right2*Mathf.Sin(u)*bx+front2*Mathf.Cos(u)*bz,alongU,radialU);
                mesh.QuadWorld(a+right*(Mathf.Cos(u)*ax)+front*(Mathf.Sin(u)*az),a+right*(Mathf.Cos(v)*ax)+front*(Mathf.Sin(v)*az),
                    b+right2*(Mathf.Cos(v)*bx)+front2*(Mathf.Sin(v)*bz),b+right2*(Mathf.Cos(u)*bx)+front2*(Mathf.Sin(u)*bz),na,nb,nc,nd,wa,wa,wb,wb,finish);
            }
        }

        static Vector3 SurfaceNormal(Vector3 around,Vector3 along,Vector3 outward)
        {Vector3 n=Vector3.Cross(around.normalized,along.normalized).normalized;return Vector3.Dot(n,outward)<0?-n:n;}

        static Vector3 BootSection(float angle,float width,float depth,float exponent,Vector3 right,Vector3 forward)
        {
            float x=Mathf.Sin(angle),z=Mathf.Cos(angle);
            return right*(Mathf.Sign(x)*Mathf.Pow(Mathf.Abs(x),exponent)*width)+
                forward*(Mathf.Sign(z)*Mathf.Pow(Mathf.Abs(z),exponent)*depth);
        }
        static Vector3 BootAround(float angle,float width,float depth,float exponent,Vector3 right,Vector3 forward)
        {return BootSection(angle+.005f,width,depth,exponent,right,forward)-BootSection(angle-.005f,width,depth,exponent,right,forward);}

        void BuildBoot(Tailoring mesh,int shin,int foot,int toe)
        {
            Vector3 ankle=bones[foot].position;
            Vector3 forward=Vector3.ProjectOnPlane(bones[toe].position-ankle,actor.up).normalized;
            if(forward.sqrMagnitude<.5f) forward=actor.forward;
            Vector3 right=Vector3.Cross(actor.up,forward).normalized;
            Vector3 shaft=(bones[shin].position-ankle).normalized;
            float[] y={-.108f,-.091f,-.052f,-.015f,.018f,.095f,.185f,.225f};
            float[] x={.058f,.059f,.060f,.058f,.052f,.053f,.056f,.057f};
            float[] z={.145f,.146f,.139f,.120f,.074f,.064f,.063f,.064f};
            float[] forwardOffset={.054f,.054f,.055f,.048f,.014f,0f,0f,0f};
            // A rounded-square toe box keeps width across the front of the
            // boot. An ellipse tapering into the ankle read as a pointed cone.
            float[] exponent={.65f,.65f,.65f,.72f,.88f,1f,1f,1f};
            for(int r=0;r<y.Length-1;r++)
            {
                Vector3 a=ankle+(y[r]>0?shaft:actor.up)*y[r]+forward*forwardOffset[r];
                Vector3 b=ankle+(y[r+1]>0?shaft:actor.up)*y[r+1]+forward*forwardOffset[r+1];
                BoneWeight wa=Weight(foot,shin,Mathf.InverseLerp(.025f,.18f,y[r]));
                BoneWeight wb=Weight(foot,shin,Mathf.InverseLerp(.025f,.18f,y[r+1]));
                for(int s=0;s<24;s++)
                {
                    float aa=s*Mathf.PI*2f/24,bb=(s+1)*Mathf.PI*2f/24;
                    Vector3 pa=BootSection(aa,x[r],z[r],exponent[r],right,forward);
                    Vector3 pb=BootSection(bb,x[r],z[r],exponent[r],right,forward);
                    Vector3 pc=BootSection(bb,x[r+1],z[r+1],exponent[r+1],right,forward);
                    Vector3 pd=BootSection(aa,x[r+1],z[r+1],exponent[r+1],right,forward);
                    Vector3 da=b-a+pd-pa,db=b-a+pc-pb;
                    Vector3 outwardA=right*Mathf.Sin(aa)+forward*Mathf.Cos(aa),outwardB=right*Mathf.Sin(bb)+forward*Mathf.Cos(bb);
                    Vector3 n0=SurfaceNormal(BootAround(aa,x[r],z[r],exponent[r],right,forward),da,outwardA);
                    Vector3 n1=SurfaceNormal(BootAround(bb,x[r],z[r],exponent[r],right,forward),db,outwardB);
                    Vector3 n2=SurfaceNormal(BootAround(bb,x[r+1],z[r+1],exponent[r+1],right,forward),db,outwardB);
                    Vector3 n3=SurfaceNormal(BootAround(aa,x[r+1],z[r+1],exponent[r+1],right,forward),da,outwardA);
                    mesh.QuadWorld(a+pa,a+pb,b+pc,b+pd,
                        n0,n1,n2,n3,wa,wa,wb,wb,r==0?Obsidian:Leather);
                }
            }
            Vector3 soleCentre=ankle-actor.up*.108f+forward*.054f;
            for(int s=0;s<24;s++)
            {
                float aa=s*Mathf.PI*2f/24,bb=(s+1)*Mathf.PI*2f/24;
                Vector3 a=soleCentre+BootSection(aa,.058f,.145f,.65f,right,forward);
                Vector3 b=soleCentre+BootSection(bb,.058f,.145f,.65f,right,forward);
                mesh.QuadWorld(soleCentre,a,b,soleCentre,-actor.up,-actor.up,-actor.up,-actor.up,
                    Weight(foot),Weight(foot),Weight(foot),Weight(foot),Obsidian);
            }
            // Raised outsole seam, visible lace bars and side stitching give
            // the slim boot an actual sole and upper, rather than a sock shape.
            for(int s=0;s<24;s++)
            {
                float aa=s*Mathf.PI*2/24,bb=(s+1)*Mathf.PI*2/24;
                Vector3 ca=ankle-actor.up*.091f+forward*.054f;
                Vector3 cb=ca+actor.up*.004f;
                Vector3 a=BootSection(aa,.0594f,.1464f,.65f,right,forward);
                Vector3 b=BootSection(bb,.0594f,.1464f,.65f,right,forward);
                Vector3 na=(right*Mathf.Sin(aa)+forward*Mathf.Cos(aa)).normalized;
                Vector3 nb=(right*Mathf.Sin(bb)+forward*Mathf.Cos(bb)).normalized;
                mesh.QuadWorld(ca+a,ca+b,cb+b,cb+a,na,nb,nb,na,Weight(foot),Weight(foot),Weight(foot),Weight(foot),NavyInset);
            }
            for(int i=0;i<4;i++)
            {
                float h=.025f+i*.027f;Vector3 p=ankle+shaft*h+forward*Mathf.Lerp(.097f,.070f,Mathf.Clamp01(h/.095f));
                BoneWeight w=Weight(foot,shin,Mathf.InverseLerp(.025f,.18f,h));
                mesh.RibbonWorld(p-right*.022f,p+right*.022f,forward,.004f,w,w,Stitch);
                mesh.RibbonWorld(p-right*.025f-shaft*.0025f,p-right*.025f+shaft*.0025f,forward,.003f,w,w,Silver);
                mesh.RibbonWorld(p+right*.025f-shaft*.0025f,p+right*.025f+shaft*.0025f,forward,.003f,w,w,Silver);
            }
            for(int side=-1;side<=1;side+=2)
                mesh.RibbonWorld(ankle+shaft*.035f+right*(side*.0545f)+forward*.012f,
                    ankle+shaft*.195f+right*(side*.0565f)+forward*.008f,right*side,.0022f,
                    Weight(foot),Weight(shin),Stitch);
            Vector3 sole=ankle-actor.up*.108f;
            var visual=actor.GetComponent<AarisCharacterVisual>();
            if(visual!=null) visual.CacheHeroBootSole(bones[foot],sole-forward*.091f,sole+forward*.199f,
                sole+forward*.054f-right*.058f,sole+forward*.054f+right*.058f);
        }

        void BuildPanel(Tailoring mesh,Vector3 waist,int panel)
        {
            const int columns=10,rows=9; int root=FirstTail+panel*2,tip=root+1;
            for(int r=0;r<rows;r++)
            {
                float v0=r/(float)rows,v1=(r+1f)/rows;
                BoneWeight w0=TailWeight(v0,root,tip),w1=TailWeight(v1,root,tip);
                for(int s=0;s<columns;s++)
                {
                    float u0=s/(float)columns,u1=(s+1f)/columns;
                    Vector3 a=PanelPoint(waist,panel,u0,v0),b=PanelPoint(waist,panel,u1,v0);
                    Vector3 cc=PanelPoint(waist,panel,u1,v1),d=PanelPoint(waist,panel,u0,v1);
                    int finish=(panel<2&&s==0)?Obsidian:(s==columns-1?NavyInset:Navy);
                    mesh.QuadWorld(World(a),World(b),World(cc),World(d),
                        actor.TransformDirection(PanelNormal(waist,panel,u0,v0)),actor.TransformDirection(PanelNormal(waist,panel,u1,v0)),
                        actor.TransformDirection(PanelNormal(waist,panel,u1,v1)),actor.TransformDirection(PanelNormal(waist,panel,u0,v1)),w0,w0,w1,w1,finish);
                    if(r==rows-1) mesh.RibbonLocal(d,cc,.003f,w1,w1,Stitch);
                }
                Vector3 edge0=PanelPoint(waist,panel,0,v0),edge1=PanelPoint(waist,panel,0,v1);
                mesh.RibbonLocal(edge0,edge1,panel<2?.0035f:.002f,w0,w1,panel<2?Crimson:Silver);
            }
        }
        Vector3 PanelPoint(Vector3 centre,int panel,float u,float v)
        {
            bool left=(panel&1)==0,front=panel<2;
            float sideSlit=Mathf.SmoothStep(0f,1f,Mathf.InverseLerp(.42f,1f,v));
            float a=front?Mathf.Lerp(17f,38f,v):90f+sideSlit*4f;
            float b=front?90f-sideSlit*4f:Mathf.Lerp(179f,167f,v);
            float angle=Mathf.Lerp(a,b,u)*Mathf.Deg2Rad;
            float flare=Mathf.SmoothStep(0f,1f,v);
            float rx=Mathf.Lerp(.164f,.245f,flare),rz=Mathf.Lerp(.116f,front?.205f:.166f,flare);
            if(front)
            {
                // Tailored ease over the moving upper thigh, tapering back
                // into the existing skirt. The waist and hem stay fitted.
                float hipEase=Mathf.SmoothStep(0f,1f,Mathf.Clamp01(v/.14f))*
                    (1f-Mathf.SmoothStep(0f,1f,Mathf.InverseLerp(.30f,.70f,v)));
                rx+=.024f*hipEase;rz+=.014f*hipEase;
            }
            float fold=(Mathf.Sin(u*Mathf.PI*4f+.5f)*.0045f+Mathf.Sin(u*Mathf.PI*2f)*.004f)*Mathf.Sin(v*Mathf.PI*.75f);
            float cut=front?.025f*Mathf.Pow(1f-u,3f):.018f*Mathf.Pow(u,4f);
            return centre+new Vector3(Mathf.Sin(angle)*(rx+fold)*(left?-1f:1f),-panelLengths[panel]*v+cut*v*v,Mathf.Cos(angle)*(rz+fold));
        }
        Vector3 PanelNormal(Vector3 centre,int panel,float u,float v)
        {
            Vector3 du=PanelPoint(centre,panel,Mathf.Min(1,u+.005f),v)-PanelPoint(centre,panel,Mathf.Max(0,u-.005f),v);
            Vector3 dv=PanelPoint(centre,panel,u,Mathf.Min(1,v+.005f))-PanelPoint(centre,panel,u,Mathf.Max(0,v-.005f));
            // These finite-difference vectors are only millimetres long.
            // Crossing them before normalization fell below Vector3's small
            // vector threshold at the waist/hem, producing zero normals and
            // a bright stippled grid from the tangent-space normal map.
            Vector3 n=Vector3.Cross(du.normalized,dv.normalized).normalized,p=PanelPoint(centre,panel,u,v)-centre;p.y=0;
            return Vector3.Dot(n,p)>=0?n:-n;
        }
        static BoneWeight TailWeight(float v,int root,int tip)
        {
            if(v<.001f)return Weight(Hips);
            if(v<.36f)return Weight(Hips,root,Mathf.SmoothStep(0,1,v/.30f));
            return Weight(root,tip,Mathf.SmoothStep(0,1,Mathf.InverseLerp(.42f,1f,v)));
        }

        bool BuildFittedNeckline(Tailoring mesh,Animator animator,
            Vector3 jacketSeamCentre,float jacketSeamX,float jacketSeamZ)
        {
            // Construction only. The scan's lower cut is asymmetric and wider
            // than its throat; a cylinder around the Neck pivot clips that cut
            // while leaving a large empty gap behind the actual neck.
            SkinnedMeshRenderer headSkin=null;
            foreach(var candidate in animator.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if(candidate.sharedMesh==null||!candidate.sharedMesh.isReadable)continue;
                foreach(var material in candidate.sharedMaterials)
                    if(material!=null&&material.name.IndexOf("Head",System.StringComparison.OrdinalIgnoreCase)>=0)
                    {headSkin=candidate;break;}
                if(headSkin!=null)break;
            }
            Transform head=animator.GetBoneTransform(HumanBodyBones.Head);
            if(headSkin==null||head==null)return false;
            Mesh source=headSkin.sharedMesh;
            Vector3[] sourceVertices=source.vertices;
            BoneWeight[] sourceWeights=source.boneWeights;
            Transform[] sourceBones=headSkin.bones;
            Matrix4x4[] bindposes=source.bindposes;
            if(sourceWeights.Length!=sourceVertices.Length||bindposes.Length!=sourceBones.Length)return false;
            int neckIndex=System.Array.IndexOf(sourceBones,bones[Neck]);
            int headIndex=System.Array.IndexOf(sourceBones,head);
            if(neckIndex<0||headIndex<0)return false;
            Vector3 origin=bones[Neck].position;
            Vector3 axis=(head.position-origin).normalized;
            Vector3 right=Vector3.ProjectOnPlane(actor.right,axis).normalized;
            if(axis.sqrMagnitude<.5f||right.sqrMagnitude<.5f)return false;
            Vector3 forward=Vector3.Cross(right,axis).normalized;
            var palette=new Matrix4x4[sourceBones.Length];
            for(int i=0;i<palette.Length;i++)
                if(sourceBones[i]!=null)palette[i]=sourceBones[i].localToWorldMatrix*bindposes[i];
            var points=new Vector3[sourceVertices.Length];
            var neckShares=new float[sourceVertices.Length];
            var headShares=new float[sourceVertices.Length];
            var canonical=new int[sourceVertices.Length];
            var weld=new Dictionary<Vector3Int,int>();
            var first=new List<int>();
            for(int i=0;i<sourceVertices.Length;i++)
            {
                BoneWeight weight=sourceWeights[i];Vector3 world=Vector3.zero;
                for(int slot=0;slot<4;slot++)
                {
                    int bone=slot==0?weight.boneIndex0:slot==1?weight.boneIndex1:slot==2?weight.boneIndex2:weight.boneIndex3;
                    float share=slot==0?weight.weight0:slot==1?weight.weight1:slot==2?weight.weight2:weight.weight3;
                    if(share<=0||bone<0||bone>=palette.Length||sourceBones[bone]==null)continue;
                    world+=palette[bone].MultiplyPoint3x4(sourceVertices[i])*share;
                    if(bone==neckIndex)neckShares[i]+=share;
                    if(bone==headIndex)headShares[i]+=share;
                }
                Vector3 delta=world-origin;
                points[i]=new Vector3(Vector3.Dot(delta,right),Vector3.Dot(delta,axis),Vector3.Dot(delta,forward));
                Vector3 q=points[i]*100000f;
                var key=new Vector3Int(Mathf.RoundToInt(q.x),Mathf.RoundToInt(q.y),Mathf.RoundToInt(q.z));
                if(!weld.TryGetValue(key,out int id)){id=first.Count;weld.Add(key,id);first.Add(i);}
                canonical[i]=id;
            }
            int[] triangles=source.triangles;
            var edges=new Dictionary<ulong,int>();
            var neckTriangles=new List<int>();
            for(int i=0;i<triangles.Length;i+=3)
            {
                int a=triangles[i],b=triangles[i+1],c=triangles[i+2];
                CountNecklineEdge(edges,canonical[a],canonical[b]);
                CountNecklineEdge(edges,canonical[b],canonical[c]);
                CountNecklineEdge(edges,canonical[c],canonical[a]);
                float low=Mathf.Min(points[a].y,Mathf.Min(points[b].y,points[c].y));
                float high=Mathf.Max(points[a].y,Mathf.Max(points[b].y,points[c].y));
                if(low<.09f&&high>-.07f){neckTriangles.Add(a);neckTriangles.Add(b);neckTriangles.Add(c);}
            }
            var boundary=new HashSet<int>();
            foreach(var edge in edges)
            {
                if(edge.Value!=1)continue;
                int a=first[(int)(edge.Key>>32)],b=first[(int)(edge.Key&0xffffffffUL)];
                if(neckShares[a]<.98f||neckShares[b]<.98f||points[a].y>.065f||points[b].y>.065f)continue;
                boundary.Add(a);boundary.Add(b);
            }
            if(boundary.Count<12||boundary.Count>128)return false;
            Vector3 minimum=Vector3.one*float.PositiveInfinity,maximum=Vector3.one*float.NegativeInfinity;
            var ring=new List<Vector3>(boundary.Count);
            foreach(int index in boundary){Vector3 p=points[index];minimum=Vector3.Min(minimum,p);maximum=Vector3.Max(maximum,p);ring.Add(p);}
            if(maximum.x-minimum.x<.08f||maximum.x-minimum.x>.27f||maximum.z-minimum.z<.05f||maximum.z-minimum.z>.22f)return false;
            Vector3 centre=(minimum+maximum)*.5f;centre.y=0;
            ring.Sort((a,b)=>NecklineAngle(a-centre).CompareTo(NecklineAngle(b-centre)));
            Vector3 WorldPoint(Vector3 p)=>origin+right*p.x+axis*p.y+forward*p.z;
            var lower=new Vector3[ring.Count];var seam=new Vector3[ring.Count];var upper=new Vector3[ring.Count];
            var seamWeights=new BoneWeight[ring.Count];var upperWeights=new BoneWeight[ring.Count];
            // Bury the construction edge in the jacket. Following every small
            // height variation of the scan cut left a visible scalloped base.
            float tuckedBaseHeight=minimum.y-.025f;
            int rayFallbacks=0;
            for(int i=0;i<ring.Count;i++)
            {
                Vector3 p=ring[i],radial=p-centre;radial.y=0;radial.Normalize();
                Vector3 basePoint=p+radial*.0045f;basePoint.y=tuckedBaseHeight;
                lower[i]=WorldPoint(basePoint);
                seam[i]=WorldPoint(p+radial*.0045f+Vector3.up*.003f);
                NecklineSurfaceRadius(points,neckTriangles,headShares,
                    centre+Vector3.up*(p.y+.003f),radial,out float seamHeadShare);
                seamWeights[i]=Weight(Neck,CollarHead,seamHeadShare);
                float height=p.y+.024f;
                float radius=NecklineSurfaceRadius(points,neckTriangles,headShares,
                    centre+Vector3.up*height,radial,out float upperHeadShare);
                if(radius<0){radius=Vector3.ProjectOnPlane(p-centre,Vector3.up).magnitude;rayFallbacks++;}
                upper[i]=WorldPoint(centre+Vector3.up*height+radial*(radius+.0045f));
                upperWeights[i]=Weight(Neck,CollarHead,upperHeadShare);
            }
            // The cut is Neck-only, but the skin just above it blends into
            // Head (the high rear is entirely Head). Copy those measured
            // influences so independent gaze motion cannot expose the skin
            // through a collar that incorrectly remains fixed to Neck.
            AddNecklineStrip(mesh,lower,seam,WorldPoint(centre),axis,true,Obsidian,null,seamWeights);
            AddNecklineStrip(mesh,seam,upper,WorldPoint(centre),axis,true,Obsidian,seamWeights,upperWeights);

            const int segments=28;
            var outsideBase=new Vector3[segments+1];var outsideTop=new Vector3[segments+1];
            var pipingBase=new Vector3[segments+1];
            var outsideBaseWeights=new BoneWeight[segments+1];var outsideTopWeights=new BoneWeight[segments+1];
            float endCos=Mathf.Cos(65f*Mathf.Deg2Rad);
            for(int i=0;i<=segments;i++)
            {
                float angle=Mathf.Lerp(65f,295f,i/(float)segments)*Mathf.Deg2Rad;
                Vector3 radial=new Vector3(Mathf.Sin(angle),0,Mathf.Cos(angle));
                Vector3 edge=SampleNecklineRing(ring,centre,angle);
                // Sew the visible collar into the real top jacket strip,
                // using its same angular facets and Chest influence. Its lower
                // edge no longer hangs ten centimetres down from the scan cut.
                float shell=Mathf.Clamp((angle*Mathf.Rad2Deg-17f)/326f*28f,0,27.999f);
                int shellIndex=Mathf.FloorToInt(shell);float shellT=shell-shellIndex;
                float a=Mathf.Lerp(17f,343f,shellIndex/28f)*Mathf.Deg2Rad;
                float b=Mathf.Lerp(17f,343f,(shellIndex+1)/28f)*Mathf.Deg2Rad;
                Vector3 baseA=jacketSeamCentre+new Vector3(Mathf.Sin(a)*jacketSeamX,0,Mathf.Cos(a)*jacketSeamZ);
                Vector3 baseB=jacketSeamCentre+new Vector3(Mathf.Sin(b)*jacketSeamX,0,Mathf.Cos(b)*jacketSeamZ);
                outsideBase[i]=World(Vector3.Lerp(baseA,baseB,shellT));
                outsideBaseWeights[i]=Weight(Chest);
                // Low open front tips stay under the jaw; the rear keeps the
                // stand-collar silhouette, fitted to actual neck skin below it.
                float rear=Mathf.Clamp01((endCos-Mathf.Cos(angle))/(endCos+1f));
                float height=Mathf.Lerp(.017f,.045f,Mathf.SmoothStep(0,1,rear));
                float radius=NecklineSurfaceRadius(points,neckTriangles,headShares,
                    centre+Vector3.up*height,radial,out float headShare);
                if(radius<0){radius=Vector3.ProjectOnPlane(edge-centre,Vector3.up).magnitude;rayFallbacks++;}
                outsideTop[i]=WorldPoint(centre+Vector3.up*height+radial*(radius+.009f));
                outsideTopWeights[i]=Weight(Neck,CollarHead,headShare);
                pipingBase[i]=outsideTop[i]-axis*.002f+(right*radial.x+forward*radial.z)*.0004f;
            }
            AddNecklineStrip(mesh,outsideBase,outsideTop,WorldPoint(centre),axis,false,Obsidian,outsideBaseWeights,outsideTopWeights);
            AddNecklineStrip(mesh,pipingBase,outsideTop,WorldPoint(centre),axis,false,Silver,outsideTopWeights,outsideTopWeights);
#if UNITY_EDITOR
            Debug.Log("HERO_COLLAR fitted boundary="+ring.Count+" neckTriangles="+(neckTriangles.Count/3)+
                " surfaceFallbacks="+rayFallbacks+" centreMetres="+centre.ToString("F4"),this);
#endif
            return true;
        }

        static void CountNecklineEdge(Dictionary<ulong,int> edges,int a,int b)
        {
            if(a==b)return;
            ulong key=((ulong)(uint)Mathf.Min(a,b)<<32)|(uint)Mathf.Max(a,b);
            edges.TryGetValue(key,out int count);edges[key]=count+1;
        }
        static float NecklineAngle(Vector3 p){float a=Mathf.Atan2(p.x,p.z);return a<0?a+Mathf.PI*2:a;}
        static Vector3 SampleNecklineRing(List<Vector3> ring,Vector3 centre,float angle)
        {
            for(int i=0;i<ring.Count;i++)
            {
                int next=(i+1)%ring.Count;float a=NecklineAngle(ring[i]-centre),b=NecklineAngle(ring[next]-centre);
                if(next==0)b+=Mathf.PI*2;
                float target=angle<a?angle+Mathf.PI*2:angle;
                if(target<=b)return Vector3.Lerp(ring[i],ring[next],Mathf.InverseLerp(a,b,target));
            }
            return ring[0];
        }
        static float NecklineSurfaceRadius(Vector3[] vertices,List<int> triangles,float[] headShares,
            Vector3 origin,Vector3 direction,out float headShare)
        {
            headShare=0f;
            float nearest=.22f;bool found=false;
            for(int i=0;i<triangles.Count;i+=3)
            {
                Vector3 a=vertices[triangles[i]],e1=vertices[triangles[i+1]]-a,e2=vertices[triangles[i+2]]-a;
                Vector3 cross=Vector3.Cross(direction,e2);float determinant=Vector3.Dot(e1,cross);
                if(Mathf.Abs(determinant)<.0000001f)continue;
                float inverse=1f/determinant;Vector3 delta=origin-a;
                float u=Vector3.Dot(delta,cross)*inverse;if(u<-.0001f||u>1.0001f)continue;
                Vector3 q=Vector3.Cross(delta,e1);float v=Vector3.Dot(direction,q)*inverse;
                if(v<-.0001f||u+v>1.0001f)continue;
                float distance=Vector3.Dot(e2,q)*inverse;
                if(distance>.001f&&distance<nearest)
                {
                    nearest=distance;found=true;
                    headShare=Mathf.Clamp01(headShares[triangles[i]]*(1-u-v)+
                        headShares[triangles[i+1]]*u+headShares[triangles[i+2]]*v);
                }
            }
            return found?nearest:-1f;
        }
        static void AddNecklineStrip(Tailoring mesh,Vector3[] lower,Vector3[] upper,
            Vector3 centre,Vector3 axis,bool closed,int finish,
            BoneWeight[] lowerWeights=null,BoneWeight[] upperWeights=null)
        {
            int count=lower.Length;
            var lowNormals=new Vector3[count];var highNormals=new Vector3[count];
            for(int i=0;i<count;i++)
            {
                int previous=i==0?(closed?count-1:0):i-1,next=i==count-1?(closed?0:i):i+1;
                Vector3 along=upper[i]-lower[i];
                Vector3 outward=Vector3.ProjectOnPlane((lower[i]+upper[i])*.5f-centre,axis);
                Vector3 a=Vector3.Cross((lower[next]-lower[previous]).normalized,along.normalized).normalized;
                Vector3 b=Vector3.Cross((upper[next]-upper[previous]).normalized,along.normalized).normalized;
                lowNormals[i]=Vector3.Dot(a,outward)<0?-a:a;
                highNormals[i]=Vector3.Dot(b,outward)<0?-b:b;
            }
            for(int i=0;i<(closed?count:count-1);i++)
            {
                int next=(i+1)%count;
                mesh.QuadWorld(lower[i],lower[next],upper[next],upper[i],
                    lowNormals[i],lowNormals[next],highNormals[next],highNormals[i],
                    lowerWeights!=null?lowerWeights[i]:Weight(Neck),
                    lowerWeights!=null?lowerWeights[next]:Weight(Neck),
                    upperWeights!=null?upperWeights[next]:Weight(Neck),
                    upperWeights!=null?upperWeights[i]:Weight(Neck),finish);
            }
        }

        void ReplaceUniform(Animator animator)
        {
            var originals=animator.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            foreach(var original in originals)
            {
                if(original==skin || original.sharedMesh==null || !original.enabled)continue;
                bool head=false;foreach(var material in original.sharedMaterials)
                    if(material!=null && material.name.IndexOf("Head",System.StringComparison.OrdinalIgnoreCase)>=0)head=true;
                if(head)continue;
                KeepHands(original);
                original.enabled=false;hiddenSources.Add(original);
            }
        }
        void KeepHands(SkinnedMeshRenderer original)
        {
            var source=original.sharedMesh;
            Vector3[] vertices=source.vertices;
            BoneWeight[] originalWeights=source.boneWeights;
            Transform[] originalBones=original.bones;
            Matrix4x4[] bindposes=source.bindposes;
            if(vertices.Length==0||originalWeights.Length!=vertices.Length||bindposes.Length!=originalBones.Length)
            {
#if UNITY_EDITOR
                Debug.LogWarning("HERO_HANDS source="+original.name+" invalid skin data: vertices="+vertices.Length+
                    " weights="+originalWeights.Length+" bones="+originalBones.Length+" bindposes="+bindposes.Length,original);
#endif
                return;
            }
            bool[] keep=new bool[vertices.Length];
            byte[] handBone=new byte[originalBones.Length];
            Matrix4x4[] skinToWorld=new Matrix4x4[originalBones.Length];
            for(int bone=0;bone<originalBones.Length;bone++)
            {
                Transform t=originalBones[bone];
                if(t==null)continue;
                if(t==bones[LeftForearm]||t==bones[LeftHand]||t.IsChildOf(bones[LeftHand]))handBone[bone]|=1;
                if(t==bones[RightForearm]||t==bones[RightHand]||t.IsChildOf(bones[RightHand]))handBone[bone]|=2;
                // Mesh vertices are in the original bind space. Bone * bindpose
                // produces world points directly, including imported FBX scales.
                // Do not apply the renderer transform a second time. BakeMesh at
                // attach time can also precede the renderer's first skin update.
                skinToWorld[bone]=t.localToWorldMatrix*bindposes[bone];
            }
            Vector3 leftWrist=bones[LeftHand].position,rightWrist=bones[RightHand].position;
            Vector3 leftAxis=(leftWrist-bones[LeftForearm].position).normalized;
            Vector3 rightAxis=(rightWrist-bones[RightForearm].position).normalized;
#if UNITY_EDITOR
            int eligibleLeft=0,eligibleRight=0,nearLeft=0,nearRight=0,keptLeft=0,keptRight=0;
            float minimumLeft=float.PositiveInfinity,minimumRight=float.PositiveInfinity;
#endif
            for(int i=0;i<vertices.Length;i++)
            {
                BoneWeight w=originalWeights[i];
                float leftShare=0,rightShare=0,totalWeight=0;
                Vector3 p=Vector3.zero;
                for(int influence=0;influence<4;influence++)
                {
                    int index=influence==0?w.boneIndex0:influence==1?w.boneIndex1:influence==2?w.boneIndex2:w.boneIndex3;
                    float weight=influence==0?w.weight0:influence==1?w.weight1:influence==2?w.weight2:w.weight3;
                    if(weight<=0||index<0||index>=originalBones.Length||originalBones[index]==null)continue;
                    if((handBone[index]&1)!=0)leftShare+=weight;
                    if((handBone[index]&2)!=0)rightShare+=weight;
                    p+=skinToWorld[index].MultiplyPoint3x4(vertices[i])*weight;
                    totalWeight+=weight;
                }
                if(Mathf.Max(leftShare,rightShare)<.55f||totalWeight<.0001f)continue;
                p/=totalWeight;
                for(int side=0;side<2;side++)
                {
                    if((side==0?leftShare:rightShare)<.55f)continue;
                    Vector3 delta=p-(side==0?leftWrist:rightWrist);
                    float distanceSquared=delta.sqrMagnitude;
                    bool near=distanceSquared<.0625f;
                    bool distal=Vector3.Dot(delta,side==0?leftAxis:rightAxis)>-.010f;
#if UNITY_EDITOR
                    if(side==0)
                    {
                        eligibleLeft++;minimumLeft=Mathf.Min(minimumLeft,distanceSquared);
                        if(near)nearLeft++;if(near&&distal)keptLeft++;
                    }
                    else
                    {
                        eligibleRight++;minimumRight=Mathf.Min(minimumRight,distanceSquared);
                        if(near)nearRight++;if(near&&distal)keptRight++;
                    }
#endif
                    if(near&&distal)keep[i]=true;
                }
            }
            var indices=new List<int>();var sourceIndices=source.triangles;
            for(int i=0;i<sourceIndices.Length;i+=3)
                if(keep[sourceIndices[i]]&&keep[sourceIndices[i+1]]&&keep[sourceIndices[i+2]])
                {indices.Add(sourceIndices[i]);indices.Add(sourceIndices[i+1]);indices.Add(sourceIndices[i+2]);}
#if UNITY_EDITOR
            Debug.Log("HERO_HANDS source="+original.name+" vertices="+vertices.Length+
                " eligibleL/R="+eligibleLeft+"/"+eligibleRight+" nearWristL/R="+nearLeft+"/"+nearRight+
                " selectedL/R="+keptLeft+"/"+keptRight+" minimumWristDistanceL/R="+
                Mathf.Sqrt(minimumLeft).ToString("F5",System.Globalization.CultureInfo.InvariantCulture)+"/"+
                Mathf.Sqrt(minimumRight).ToString("F5",System.Globalization.CultureInfo.InvariantCulture)+
                " triangles="+(indices.Count/3),original);
#endif
            if(indices.Count==0)return;
            var map=new Dictionary<int,int>();var vv=new List<Vector3>();var nn=new List<Vector3>();var uvv=new List<Vector2>();var ww=new List<BoneWeight>();
            var ov=vertices;var on=source.normals;var ou=source.uv;var ow=originalWeights;
            for(int i=0;i<indices.Count;i++)
            {
                int old=indices[i];int next;
                if(!map.TryGetValue(old,out next)) { next=vv.Count;map.Add(old,next);vv.Add(ov[old]);nn.Add(on[old]);uvv.Add(ou[old]);ww.Add(ow[old]); }
                indices[i]=next;
            }
            var hands=new Mesh{name="Original articulated gloves only"};hands.SetVertices(vv);hands.SetNormals(nn);hands.SetUVs(0,uvv);
            hands.SetTriangles(indices,0);hands.boneWeights=ww.ToArray();hands.bindposes=source.bindposes;hands.RecalculateTangents();hands.RecalculateBounds();
            ownedMeshes.Add(hands);
            var go=new GameObject("Hero articulated gloves");go.layer=original.gameObject.layer;go.transform.SetParent(original.transform,false);
            var renderer=go.AddComponent<SkinnedMeshRenderer>();renderer.sharedMesh=hands;renderer.bones=original.bones;renderer.rootBone=original.rootBone;
            gloves.Add(renderer);
            renderer.sharedMaterial=original.sharedMaterial;renderer.localBounds=original.localBounds;renderer.quality=original.quality;
            renderer.shadowCastingMode=ShadowCastingMode.On;renderer.receiveShadows=true;
        }

        void OnEnable(){historyReady=false;}
        void LateUpdate()
        {
            if(actor==null||hips==null||skin==null)return;
            float rawDt=Time.deltaTime;if(rawDt<=.00001f)return;float dt=Mathf.Min(rawDt,.05f);
            Vector3 position=actor.position;float yaw=actor.eulerAngles.y,yawRate=0;
            if(historyReady&&(position-lastPosition).sqrMagnitude<4f&&rawDt<.35f)yawRate=Mathf.Clamp(Mathf.DeltaAngle(lastYaw,yaw)/rawDt,-480,480);
            else{turnLag=0;speedBlend=0;}
            lastPosition=position;lastYaw=yaw;historyReady=true;
            Vector3 velocity=controller!=null?controller.velocity:Vector3.zero;
            speedBlend=Mathf.Lerp(speedBlend,Mathf.Clamp01(new Vector2(velocity.x,velocity.z).magnitude/6f),1-Mathf.Exp(-dt*10f));
            turnLag=Mathf.Lerp(turnLag,Mathf.Clamp(-yawRate*.024f,-10f,10f),1-Mathf.Exp(-dt*7f));
            float crouch=actions!=null&&actions.Stance==AarisBattleActions.PlayerStance.Crouching?1:0;
            float prone=actions!=null&&actions.Stance==AarisBattleActions.PlayerStance.Prone?1:0;
            // Follow the sampled hips on the way up as well as down. A
            // separate intent filter dropped the hem below the ground before
            // the body started rising out of prone.
            crouchBlend=pose!=null ? pose.SampledCrouch : Mathf.Lerp(crouchBlend,crouch,1-Mathf.Exp(-dt*10f));
            proneBlend=pose!=null ? pose.SampledProne : Mathf.Lerp(proneBlend,prone,1-Mathf.Exp(-dt*9f));
            Vector3 torsoUp=(chest.position-hips.position).normalized;
            float floor=Mathf.Min(leftFoot.position.y,rightFoot.position.y)-.108f;
            // All four panels use the same actor frame and time sample.
            Vector3 actorUp = actor.up;
            Vector3 actorRight = actor.right;
            Vector3 actorForward = actor.forward;
            // In prone the chest rises above the hips. Extending that
            // pitch backwards drives the hem through the ground. Follow
            // the cached support plane while retaining the torso heading.
            Vector3 point = default, normal = Vector3.up;
            bool supported = proneBlend>.001f && actions!=null &&
                actions.TryGetProneSupportPlane(out point, out normal);
            if(supported)
            {
                Vector3 alongGround=Vector3.ProjectOnPlane(torsoUp,normal);
                if(alongGround.sqrMagnitude>.01f) torsoUp=alongGround.normalized;
            }
            float laid = Mathf.SmoothStep(0f,1f,Mathf.InverseLerp(.12f,.63f,proneBlend));
            Vector3 up = Vector3.Slerp(actorUp, torsoUp, laid);
            Vector3 panelRight = supported ? Vector3.Slerp(actorRight,
                Vector3.Cross(normal, torsoUp).normalized, laid) : actorRight;
            Vector3 forward = Vector3.Cross(panelRight, up).normalized;
            if (forward.sqrMagnitude < .5f) forward = actorForward;
            Quaternion frame = Quaternion.LookRotation(forward, up);
            float time = Time.time;
            float gaitTime = time * 8.1f;
            float leftGait = Mathf.Sin(gaitTime) * speedBlend * 2f;
            float rightGait = Mathf.Sin(gaitTime + 1.3f) * speedBlend * 2f;
            float idleSway = Mathf.Sin(time * 1.7f) * .35f;
            float damping = 1f - laid * .85f;
            for(int i=0;i<4;i++)
            {
                bool front=i<2,left=(i&1)==0;
                Vector3 anchor=hips.TransformPoint(tailAnchors[i]);
                // The upper seam is root-weighted. Moving just the flexible
                // tip cannot protect it during a cross-slope crawl.
                if (front && supported)
                    anchor += normal * (.012f * laid * Mathf.InverseLerp(.995f, .94f, normal.y));
                float gait = left ? leftGait : rightGait;
                float tilt=(front?-7f:3f)+speedBlend*(front?5f:13f)+gait;
                Vector3 leg=bones[left?LeftShin:RightShin].position-bones[left?LeftThigh:RightThigh].position;
                float legUp = -Vector3.Dot(leg, actorUp);
                float sidePitch = Mathf.Atan2(Vector3.Dot(leg, actorRight), legUp) * Mathf.Rad2Deg;
                float sideClearance=Mathf.Clamp(sidePitch,-16f,16f)*(front?.60f:.25f);
                if(front)
                {
                    float legPitch = Mathf.Atan2(Vector3.Dot(leg, actorForward), legUp) * Mathf.Rad2Deg;
                    tilt=Mathf.Lerp(tilt,-Mathf.Clamp(legPitch,0,105f),Mathf.Clamp01(.25f+crouchBlend*.75f+speedBlend*.50f));
                }
                else
                {
                    float available=Mathf.Max(.02f,anchor.y-floor-.055f);
                    float clear=Mathf.Acos(Mathf.Clamp01(available/panelLengths[i]))*Mathf.Rad2Deg;
                    tilt=Mathf.Max(tilt,Mathf.Max(clear+7f,crouchBlend*40f));
                }
                float rootTilt = tilt * damping;
                if(!front && supported && laid > 0f)
                {
                    // The squat uses vertical clearance from the boots.
                    // In prone that flares the coat into the air. Drape the
                    // rear panels over each thigh, including the crawl stroke.
                    float thighAngle = Mathf.Atan2(Vector3.Dot(leg, normal),
                        Mathf.Max(.1f, -Vector3.Dot(leg, torsoUp))) * Mathf.Rad2Deg;
                    rootTilt = Mathf.Lerp(rootTilt, Mathf.Clamp(thighAngle + 3f, -5f, 9f), laid);
                }
                tailRoots[i].SetPositionAndRotation(anchor, frame * Quaternion.Euler(
                    rootTilt, turnLag * damping,
                    (left ? -1.5f : 1.5f) + sideClearance * damping + idleSway));
                float hemTilt=(front?5f:-6f)+speedBlend*6f;
                if(front)
                {
                    // Follow the thigh only in the upper half; the free hem
                    // hangs down instead of becoming a rigid horizontal apron.
                    float gravityHem=Mathf.Clamp(-tilt*damping-12f,0f,82f);
                    hemTilt=Mathf.Lerp(hemTilt,gravityHem,crouchBlend*(1f-proneBlend));
                }
                else hemTilt-=crouchBlend*18f;
                tailTips[i].localRotation=Quaternion.Euler(hemTilt,turnLag*.25f*damping,gait*.3f);
                // Always reset the bind offset. A previous lift must not
                // persist after standing up or moving off a slope.
                Transform tip=tailTips[i];
                tip.localPosition=Vector3.down*(panelLengths[i]*.53f);
                StepSupport step=left ? leftStep : rightStep;
                bool squatSupport=!supported && crouchBlend>.02f &&
                    step.frame==Time.frameCount && step.normal.y>.4f;
                if(supported || squatSupport)
                {
                    Vector3 floorPoint=supported ? point : step.point;
                    Vector3 floorNormal=supported ? normal : step.normal;
                    Matrix4x4 rootMatrix=tailRoots[i].localToWorldMatrix;
                    Matrix4x4 tipMatrix=tip.localToWorldMatrix;
                    if(front && supported && laid>.5f)
                    {
                        // These points barely follow the flexible tip. Move
                        // the root and its child together, then solve the hem
                        // with the remaining clearance on the same frame.
                        float raise=0f;
                        for(int j=i*FrontSamples;j<(i+1)*FrontSamples;j++)
                        {
                            SeamSample seam=frontSamples[j];
                            Vector3 p=Vector3.Lerp(rootMatrix.MultiplyPoint3x4(seam.root),
                                tipMatrix.MultiplyPoint3x4(seam.tip),seam.tipWeight);
                            float gap=Vector3.Dot(p-floorPoint,floorNormal);
                            if(gap+raise<.10f)
                                raise=Mathf.Max(raise,.010f+actions.ProneSurfaceRise(p)-gap);
                        }
                        if(raise>0f)
                        {
                            tailRoots[i].position+=floorNormal*Mathf.Min(.045f,raise);
                            rootMatrix=tailRoots[i].localToWorldMatrix;
                            tipMatrix=tip.localToWorldMatrix;
                        }
                    }
                    float lift=0f;
                    int start=i*SamplesPerPanel;
                    for(int j=start;j<start+SamplesPerPanel;j++)
                    {
                        SeamSample seam=hemSamples[j];
                        Vector3 p=Vector3.Lerp(rootMatrix.MultiplyPoint3x4(seam.root),
                            tipMatrix.MultiplyPoint3x4(seam.tip),seam.tipWeight);
                        float gap=Vector3.Dot(p-floorPoint,floorNormal);
                        if(gap + lift*seam.tipWeight < .10f)
                        {
                            float rise=supported ? actions.ProneSurfaceRise(p) :
                                step.tile.Rise(p,floorPoint,floorNormal);
                            lift=Mathf.Max(lift,(.012f+rise-gap)/seam.tipWeight);
                        }
                    }
                    if(lift>0f) tip.position+=floorNormal*Mathf.Min(.125f,lift);
                }
            }
        }
        void OnDestroy(){foreach(var mesh in ownedMeshes)if(mesh!=null)Destroy(mesh);}
        Vector3 World(Vector3 p)=>actor.TransformPoint(p);
        Vector3 Local(Vector3 p)=>actor.InverseTransformPoint(p);
        Transform MakeBone(string name,Vector3 position,Quaternion rotation){var t=new GameObject(name).transform;t.SetParent(transform,false);t.SetPositionAndRotation(position,rotation);return t;}
        static Transform MakeTip(string name,Transform parent,float length){var t=new GameObject(name).transform;t.SetParent(parent,false);t.localPosition=Vector3.down*length;return t;}
        static BoneWeight Weight(int a,int b=-1,float wb=0){wb=Mathf.Clamp01(wb);if(b<0)return new BoneWeight{boneIndex0=a,weight0=1};return wb<=.5f?new BoneWeight{boneIndex0=a,boneIndex1=b,weight0=1-wb,weight1=wb}:new BoneWeight{boneIndex0=b,boneIndex1=a,weight0=wb,weight1=1-wb};}
        static Material FinishMaterial(){if(sharedFinish==null)sharedFinish=Resources.Load<Material>("AarisCharacters/Primary/TacticalSoldier/Vanguard/AarisVanguardCoat");return sharedFinish;}
        // Mesh construction helpers follow below.
        sealed class Tailoring
        {
            readonly AarisVanguardCoat owner;
            readonly List<Vector3> vertices = new List<Vector3>(18000);
            readonly List<Vector3> normals = new List<Vector3>(18000);
            readonly List<Vector2> uv = new List<Vector2>(18000);
            readonly List<BoneWeight> weights = new List<BoneWeight>(18000);
            readonly List<int> triangles = new List<int>(24000);
            public int IndexCount => triangles.Count;
            public Tailoring(AarisVanguardCoat owner) { this.owner = owner; }

            public void ShellQuad(Vector3 ca, float xa, float za, Vector3 cb, float xb, float zb,
                float angleA, float angleB, BoneWeight wa, BoneWeight wb, int finish, int subdivisions = 1)
            {
                if (subdivisions > 1) { for (int part=0;part<subdivisions;part++) ShellQuad(ca,xa,za,cb,xb,zb,Mathf.Lerp(angleA,angleB,part/(float)subdivisions),Mathf.Lerp(angleA,angleB,(part+1f)/subdivisions),wa,wb,finish); return; }
                float a = angleA * Mathf.Deg2Rad, b = angleB * Mathf.Deg2Rad;
                Vector3 pa = ca + new Vector3(Mathf.Sin(a) * xa, 0, Mathf.Cos(a) * za);
                Vector3 pb = ca + new Vector3(Mathf.Sin(b) * xa, 0, Mathf.Cos(b) * za);
                Vector3 pc = cb + new Vector3(Mathf.Sin(b) * xb, 0, Mathf.Cos(b) * zb);
                Vector3 pd = cb + new Vector3(Mathf.Sin(a) * xb, 0, Mathf.Cos(a) * zb);
                float dy = Mathf.Max(.005f, cb.y - ca.y);
                float slopeX = (xb - xa) / dy, slopeZ = (zb - za) / dy;
                Vector3 na = ShellNormal(a, xa, za, slopeX, slopeZ);
                Vector3 nb = ShellNormal(b, xa, za, slopeX, slopeZ);
                Vector3 nc = ShellNormal(b, xb, zb, slopeX, slopeZ);
                Vector3 nd = ShellNormal(a, xb, zb, slopeX, slopeZ);
                QuadWorld(owner.World(pa), owner.World(pb), owner.World(pc), owner.World(pd),
                    owner.actor.TransformDirection(na), owner.actor.TransformDirection(nb),
                    owner.actor.TransformDirection(nc), owner.actor.TransformDirection(nd), wa, wa, wb, wb, finish);
            }
            static Vector3 ShellNormal(float angle, float x, float z, float dx, float dz)
            {
                float s = Mathf.Sin(angle), c = Mathf.Cos(angle);
                return new Vector3(s / x, -s * s * dx / x - c * c * dz / z, c / z).normalized;
            }
            public void QuadLocal(Vector3 a, Vector3 b, Vector3 c, Vector3 d,
                BoneWeight wa, BoneWeight wb, BoneWeight wc, BoneWeight wd, int finish)
            {
                Vector3 aw = owner.World(a), bw = owner.World(b), cw = owner.World(c), dw = owner.World(d);
                Vector3 n = Vector3.Cross((bw - aw).normalized, (dw - aw).normalized).normalized;
                if (Vector3.Dot(n, (aw + bw + cw + dw) * .25f - owner.hips.position) < 0f) n = -n;
                QuadWorld(aw, bw, cw, dw, n, n, n, n, wa, wb, wc, wd, finish);
            }
            public void TriangleWorld(Vector3 a,Vector3 b,Vector3 c,Vector3 normal,BoneWeight weight,int finish)
            {
                int start=vertices.Count;
                Add(a,normal,weight,finish,.5f,.5f); Add(b,normal,weight,finish,0f,0f); Add(c,normal,weight,finish,1f,0f);
                bool reverse=Vector3.Dot(Vector3.Cross(b-a,c-a),normal)<0f;
                triangles.Add(start);triangles.Add(start+(reverse?2:1));triangles.Add(start+(reverse?1:2));
            }
            public void QuadWorld(Vector3 a, Vector3 b, Vector3 c, Vector3 d,
                Vector3 na, Vector3 nb, Vector3 nc, Vector3 nd,
                BoneWeight wa, BoneWeight wb, BoneWeight wc, BoneWeight wd, int finish)
            {
                int start = vertices.Count;
                Add(a, na, wa, finish, 0, 0); Add(b, nb, wb, finish, 1, 0);
                Add(c, nc, wc, finish, 1, 1); Add(d, nd, wd, finish, 0, 1);
                bool reverse = Vector3.Dot(Vector3.Cross(b - a, c - a), na + nb + nc) < 0f;
                triangles.Add(start);
                triangles.Add(start + (reverse ? 2 : 1));
                triangles.Add(start + (reverse ? 1 : 2));
                triangles.Add(start);
                triangles.Add(start + (reverse ? 3 : 2));
                triangles.Add(start + (reverse ? 2 : 3));
            }
            void Add(Vector3 p, Vector3 n, BoneWeight w, int finish, float u, float v)
            {
                vertices.Add(owner.transform.InverseTransformPoint(p));
                normals.Add(owner.transform.InverseTransformDirection(n));
                weights.Add(w);
                // Wide atlas gutters protect cloth colour at normal TPP mip
                // levels. Thin metal seams sample the tile's central patch so
                // their narrow screen width cannot pull other tiles into a mip.
                if (finish == Silver || finish == Gold)
                { u = .49f + u * .02f; v = .49f + v * .02f; }
                else
                {
                    // Small sleeve/panel quads must not sample neighbouring
                    // metal atlas cells as their mip footprint grows. Keep a
                    // 24px colour gutter and a real 16px fabric/normal patch.
                    u = (1f + u) / 3f; v = (1f + v) / 3f;
                }
                uv.Add(new Vector2(((finish % 4) * 64f + 8f + u * 48f) / 256f,
                    ((finish / 4) * 64f + 8f + v * 48f) / 128f));
            }
            public void RibbonLocal(Vector3 a, Vector3 b, float width, BoneWeight wa, BoneWeight wb, int finish)
            {
                Vector3 line = (b - a).normalized;
                Vector3 normal = new Vector3((a.x + b.x) * .5f, 0f, (a.z + b.z) * .5f);
                if (normal.sqrMagnitude < .001f) normal = Vector3.forward;
                normal.Normalize();
                Vector3 side = Vector3.Cross(line, normal).normalized * (width * .5f);
                Vector3 lift = normal * .0015f;
                QuadLocal(a - side + lift, a + side + lift, b + side + lift, b - side + lift,
                    wa, wa, wb, wb, finish);
            }
            public void RibbonWorld(Vector3 a, Vector3 b, Vector3 normal, float width, BoneWeight wa, BoneWeight wb, int finish)
            {
                Vector3 side=Vector3.Cross((b-a).normalized,normal).normalized*width*.5f;
                QuadWorld(a-side,a+side,b+side,b-side,normal,normal,normal,normal,wa,wa,wb,wb,finish);
            }
            public void PlateLocal(Vector3 p, float width, float height, BoneWeight weight, int finish)
            {
                QuadLocal(p + new Vector3(-width*.5f,-height*.5f,0), p + new Vector3(width*.5f,-height*.5f,0),
                    p + new Vector3(width*.5f,height*.5f,0), p + new Vector3(-width*.5f,height*.5f,0),
                    weight, weight, weight, weight, finish);
            }
            public Mesh Finish(Transform[] bones)
            {
                var mesh = new Mesh { name = "Vanguard Complete Tailored Hero Outfit" };
                // Adjacent tailoring strips share their geometric normal even
                // where UV atlas seams require separate vertices.
                var sums=new Dictionary<Vector3Int,Vector3>();
                for(int i=0;i<vertices.Count;i++)
                {
                    Vector3 p=vertices[i]*100000f;var key=new Vector3Int(Mathf.RoundToInt(p.x),Mathf.RoundToInt(p.y),Mathf.RoundToInt(p.z));
                    sums.TryGetValue(key,out Vector3 n);sums[key]=n+normals[i];
                }
                for(int i=0;i<vertices.Count;i++)
                {Vector3 p=vertices[i]*100000f;var key=new Vector3Int(Mathf.RoundToInt(p.x),Mathf.RoundToInt(p.y),Mathf.RoundToInt(p.z));normals[i]=sums[key].normalized;}
                // Only the lobby keeps a second set of coordinates. A match
                // creates the selected garment once with no wardrobe buffers.
                if (owner.pose != null && owner.pose.IsLobbyPreview)
                {
                    owner.originalUV = new List<Vector2>(uv);
                    owner.previewUV = uv;
                }
                if (owner.Equipped == AarisOutfit.Firebrand || owner.Equipped == AarisOutfit.Frostline)
                    for (int i = 0; i < uv.Count; i++) uv[i] = Fabric(uv[i], owner.Equipped);
                mesh.SetVertices(vertices); mesh.SetNormals(normals); mesh.SetUVs(0, uv);
                mesh.SetTriangles(triangles, 0); mesh.boneWeights = weights.ToArray();
                var bind = new Matrix4x4[bones.Length];
                for (int i = 0; i < bones.Length; i++) bind[i] = bones[i].worldToLocalMatrix * owner.transform.localToWorldMatrix;
                mesh.bindposes = bind;
                mesh.RecalculateTangents(); mesh.RecalculateBounds();
                mesh.UploadMeshData(false);
                return mesh;
            }
        }
    }
}
