#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Aaris.MapReview.Editor
{
    /// <summary>Offline, metre-based architectural recipes. No runtime generation or per-frame allocation.</summary>
    public static class AarisBattleRoyaleHouseGeometry
    {
        public const string Revision = "rural-open-homes-v8-interior-reflectance";
        internal const int BreachedMasonryStyle = 3;
        public const float FloorHeight = 3.1f;
        // Real clear apertures, measured in world metres. A 1.80 x .62 m
        // standing rival keeps .66 m total lateral room through a domestic door.
        public const float DoorWidth = 1.28f, DoorHeight = 2.25f, InteriorDoorWidth = 1.35f;
        // Vaults use the unchanged standing capsule and .90 m player jump;
        // their lintel must stay above the 2.70 m head-at-apex envelope.
        public const float WindowSill = AarisArchitecturalTraversal.MaximumAuthoredWindowSill, WindowHeight = 2.10f;
        public static readonly string[] Styles = {
            "CourtyardParapet", "GabledFarmhouse", "ForestCabin", "BreachedMasonry", "VerandaCottage",
            "ExternalStairHouse", "InternalLStairHouse", "InternalUStairHouse"
        };

        [Serializable] public struct Solid
        {
            public Vector3 center, size;
            public Quaternion rotation;
        }
        [Serializable] public struct Aperture
        {
            public string kind;
            public Vector3 center, size;
            public Quaternion rotation;
        }
        [Serializable] public struct StairRoute
        {
            public string kind;
            public Vector3[] points;
            public float clearWidth, slopeDegrees, maximumVisualRiser;
        }
        [Serializable] public struct TraversalRoute
        {
            public string kind;
            public Vector3[] points;
            public float clearWidth;
        }
        [Serializable] public sealed class Specification
        {
            public int style, variant;
            public float width, depth, scale = 1f;
            public Vector3 localOrigin;
            public float frontGround, backGround, stairGround;
        }
        public sealed class Result
        {
            public Mesh[] levels;
            public Mesh collision;
            public Solid[] solids;
            public Aperture[] apertures;
            public StairRoute[] stairs;
            public TraversalRoute[] traversalRoutes;
            public int[] triangles;
            public Bounds bounds;
            public AarisArchitectureAmbientVisibility.Statistics ambientVisibility;
        }
        struct Opening
        {
            internal float center, width, sill, height;
            internal string kind;
            internal Opening(float c, float w, float s, float h, string k)
            { center = c; width = w; sill = s; height = h; kind = k; }
        }
        // Visual-only roles. They never enter collider generation or route planning.
        enum SurfaceRole { General, StairRamp, StairTread, StairLanding, FlatRoof, Parapet }
        // Authored surface colour, not measured AO or a baked lightmap. The short
        // colour bands need their own visual vertices; a four-corner wall would
        // spread the same tint over the entire storey.
        sealed class WallTreatment
        {
            internal readonly Vector3 center;
            internal readonly float length, floorY, outward;
            internal readonly bool alongX;
            internal readonly Opening[] openings;
            readonly float phase;
            readonly bool timber;
            internal WallTreatment(Vector3 c, float l, float y, bool x, float outside, Opening[] holes, int style, int variant)
            { center = c; length = l; floorY = y; alongX = x; outward = outside; openings = holes; timber = style == 2; phase = style * 1.73f + variant * .79f + (x ? .43f : 2.11f); }
            internal float Along(Vector3 point) { return alongX ? point.x - center.x : point.z - center.z; }
            internal Color Colour(Vector3 point, Vector3 normal, Color tint)
            {
                float h = Along(point), y = point.y - floorY;
                float face = alongX ? normal.z : normal.x;
                bool inside = outward == 0 || face * outward < -.5f;
                float baseHeight = .16f + .06f * Mathf.Sin(h * .91f + phase) + .04f * Mathf.Sin(h * 2.17f - phase);
                float baseDirt = floorY < .1f ? .15f * (1 - Smooth(baseHeight, baseHeight + .55f, y)) : .05f * (1 - Smooth(0, .18f, y));
                float upperContact = (inside ? .11f * (1 - Smooth(0, .31f, FloorHeight - y)) :
                    .12f * (1 - Smooth(0, .18f, FloorHeight - y)));
                float cornerContact = (inside ? .07f : .04f) * (1 - Smooth(0, .28f, length * .5f - Mathf.Abs(h)));
                float revealContact = 0, sillStain = 0, windowBounce = 0;
                foreach (Opening hole in openings)
                {
                    float dx = Mathf.Max(Mathf.Abs(h - hole.center) - hole.width * .5f, 0);
                    float dy = Mathf.Max(Mathf.Max(hole.sill - y, y - hole.sill - hole.height), 0);
                    revealContact = Mathf.Max(revealContact, .075f * (1 - Smooth(.015f, .24f, Mathf.Sqrt(dx * dx + dy * dy))));
                    if (inside && (hole.kind == "window" || hole.kind == "doorway"))
                        windowBounce = Mathf.Max(windowBounce, .10f * (1 - Smooth(.10f, 1.12f, Mathf.Sqrt(dx * dx + dy * dy))));
                    if (inside || timber || hole.kind != "window") continue;
                    float below = hole.sill - y;
                    float sillEdge = Mathf.Abs(Mathf.Abs(h - hole.center) - hole.width * .5f);
                    float runoffLength = .58f + .18f * Mathf.Sin(hole.center * .93f + phase);
                    float runoff = Smooth(-.025f, .08f, below) * (1 - Smooth(.12f, runoffLength, below));
                    sillStain = Mathf.Max(sillStain, runoff * (1 - Smooth(.045f, .24f, sillEdge)));
                }
                float patch = Mathf.PerlinNoise(h * .24f + phase, point.y * .46f + phase * .41f + outward * 1.8f);
                float broadVariation = 1 + (inside ? .11f : timber ? .24f : .48f) * (Smooth(.20f, .82f, patch) - .5f);
                // Interior limewash and the ground-storey mineral plinth are
                // pigments carried in vertex RGB, not extra surface overlays.
                // The real openings are untouched and remain full clear width.
                if (inside && !timber)
                {
                    tint = Color.Lerp(tint, new Color(.93f,.91f,.84f), .76f);
                    // Reuse the existing wall rows for a worn skirting band.
                    // Stop at the broad faces so thresholds and jambs stay clean.
                    if (Mathf.Abs(face) > .9f && floorY < .1f)
                    {
                        float skirting = 1f - Smooth(.045f, .18f, y);
                        tint = Color.Lerp(tint, new Color(.63f,.59f,.51f), .34f * skirting);
                    }
                }
                else if (!inside && !timber && floorY < .1f)
                {
                    float plinth = 1 - Smooth(.17f, .34f + baseHeight * .24f, y);
                    tint = Color.Lerp(tint, new Color(.44f,.42f,.36f), .66f * plinth);
                    float dampHeight = .76f + .38f * patch;
                    float moisture = (1 - Smooth(.45f, dampHeight, y)) * (1 - plinth);
                    tint = Color.Lerp(tint, new Color(.61f,.55f,.46f), .20f * moisture);
                }
                // Softer, irregular wash below the sill uses the existing
                // facade vertices and leaves the interior limewash clean.
                tint = Color.Lerp(tint, new Color(.41f,.38f,.32f), .44f * sillStain);
                float faceTone = inside ? .98f : 1f;
                if (Mathf.Abs(face) < .5f && Mathf.Abs(normal.y) < .5f) faceTone *= .86f; // Actual 26 cm jamb reveal.
                if (normal.y < -.5f) faceTone *= .88f; // Actual lintel underside.
                float shade = Mathf.Clamp((faceTone - baseDirt - upperContact - cornerContact - revealContact + windowBounce) * broadVariation, .68f, 1.07f);
                return new Color(tint.r * shade, tint.g * shade, tint.b * shade, 1);
            }
            static float Smooth(float a, float b, float value) { return Mathf.SmoothStep(0, 1, Mathf.InverseLerp(a, b, value)); }
        }
        sealed class Surface
        {
            readonly Specification spec;
            readonly int lod;
            readonly List<Vector3> positions = new List<Vector3>();
            readonly List<Vector2> uv = new List<Vector2>();
            readonly List<Color> colors = new List<Color>();
            readonly List<int>[] triangles = { new List<int>(), new List<int>(), new List<int>() };
            internal Surface(Specification s, int level = -1) { spec = s; lod = level; }
            internal void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, int material, Color tint, float ao = 1f, WallTreatment treatment = null, bool roomContact = false)
            {
                int first = positions.Count;
                Vector3[] p = { a, b, c, d };
                // Adjacent carved wall segments share a metre-space texture origin.
                // Restarting UV0 at every jamb/lintel visibly repeats scanned dirt.
                Vector3 axisU = (b - a).normalized, axisV = (c - b).normalized;
                Vector3 normal = Vector3.Cross(b - a, d - a).normalized;
                for (int i = 0; i < 4; i++)
                {
                    positions.Add(spec.localOrigin + p[i] / spec.scale);
                    var uvMetres = new Vector2(Vector3.Dot(p[i], axisU), Vector3.Dot(p[i], axisV));
                    if (roomContact && spec.style == 2 && material == 0)
                        uvMetres.y = uvMetres.y * .80f + spec.variant * .29f;
                    uv.Add(uvMetres);
                    // Vertex illumination is a modest contact/dust term, never painted black.
                    float dirt = Mathf.Lerp(.80f, 1f, Mathf.Clamp01((p[i].y + .05f) / 1.45f));
                    colors.Add(treatment != null ? treatment.Colour(p[i], normal, tint) : roomContact ? RoomColour(p[i],normal,tint,ao*dirt) :
                        new Color(tint.r * Mathf.Max(.68f, ao * dirt), tint.g * Mathf.Max(.68f, ao * dirt), tint.b * Mathf.Max(.68f, ao * dirt), 1));
                }
                triangles[material].AddRange(new[] { first, first + 1, first + 2, first, first + 2, first + 3 });
            }
            internal void Triangle(Vector3 a, Vector3 b, Vector3 c, int material, Color tint, Color? tintB = null, Color? tintC = null)
            {
                int first = positions.Count;
                positions.Add(spec.localOrigin + a / spec.scale);
                positions.Add(spec.localOrigin + b / spec.scale);
                positions.Add(spec.localOrigin + c / spec.scale);
                float u = Vector3.Cross(b-a,c-a).z < 0 ? -1 : 1;
                uv.Add(new Vector2(a.x*u, a.y)); uv.Add(new Vector2(b.x*u, b.y)); uv.Add(new Vector2(c.x*u, c.y));
                colors.Add(tint); colors.Add(tintB ?? tint); colors.Add(tintC ?? tint);
                triangles[material].AddRange(new[] { first, first + 1, first + 2 });
            }
            internal void Gable(Vector3 a, Vector3 apex, Vector3 c, Color tint)
            {
                if (lod == 2) { Triangle(a,apex,c,0,Tone(tint,.97f)); return; }
                float half = Mathf.Abs(c.x-a.x)*.5f, rise = apex.y-a.y, slope = rise/half;
                float innerPeak = apex.y-.22f*Mathf.Sqrt(1+slope*slope), innerBase = a.y+.16f;
                float innerHalf = half*(innerPeak-innerBase)/rise;
                Vector3 ia = new Vector3(apex.x+Mathf.Sign(a.x-apex.x)*innerHalf,innerBase,a.z);
                Vector3 ib = new Vector3(apex.x,innerPeak,apex.z);
                Vector3 ic = new Vector3(apex.x+Mathf.Sign(c.x-apex.x)*innerHalf,innerBase,c.z);
                Color edge = Tone(tint,.93f), inner = Tone(tint,1.01f);
                Triangle(a,apex,ib,0,edge,edge,inner); Triangle(a,ib,ia,0,edge,inner,inner);
                Triangle(apex,c,ic,0,edge,edge,inner); Triangle(apex,ic,ib,0,edge,inner,inner);
                Triangle(c,a,ia,0,edge,edge,inner); Triangle(c,ia,ic,0,edge,inner,inner);
                if (lod == 1) Triangle(ia,ib,ic,0,inner);
                else
                {
                    Vector3 middle = (ia+ib+ic)/3;
                    Color patch = Tone(tint,1 + .035f*Mathf.Sin(half*.7f+spec.style));
                    Triangle(ia,ib,middle,0,inner,inner,patch);
                    Triangle(ib,ic,middle,0,inner,inner,patch);
                    Triangle(ic,ia,middle,0,inner,inner,patch);
                }
            }
            void WallFace(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color tint, WallTreatment treatment)
            {
                Vector3 normal = Vector3.Cross(b-a,d-a).normalized;
                float broadFace = Mathf.Abs(treatment.alongX ? normal.z : normal.x);
                if (broadFace < .9f) { Quad(a,b,c,d,0,tint,1,treatment); return; }
                var horizontal = new List<float> { 0, 1 };
                var vertical = new List<float> { 0, 1 };
                float from = treatment.Along(a), to = treatment.Along(b);
                if (lod < 2)
                {
                    int divisions = Mathf.CeilToInt(Mathf.Abs(to-from)/(lod == 0 ? 2.8f : 4.8f));
                    for (int i = 1; i < divisions; i++) AddCut(horizontal,(float)i/divisions);
                    AddCut(horizontal,(-treatment.length*.5f+.24f-from)/(to-from));
                    AddCut(horizontal,(treatment.length*.5f-.24f-from)/(to-from));
                    foreach (Opening hole in treatment.openings)
                    {
                        AddCut(horizontal,(hole.center-hole.width*.5f-.20f-from)/(to-from));
                        AddCut(horizontal,(hole.center+hole.width*.5f+.20f-from)/(to-from));
                    }
                }
                float[] rows = lod == 0 ? new[] { .10f,.32f,.72f,FloorHeight*.5f,FloorHeight-.38f,FloorHeight-.14f } :
                    lod == 1 ? new[] { .28f,FloorHeight*.5f,FloorHeight-.24f } : new[] { FloorHeight*.5f };
                foreach (float row in rows) AddCut(vertical,(treatment.floorY+row-a.y)/(d.y-a.y));
                horizontal.Sort(); vertical.Sort();
                for (int y = 0; y < vertical.Count-1; y++)
                    for (int x = 0; x < horizontal.Count-1; x++)
                    {
                        Vector3 p = a+(b-a)*horizontal[x]+(d-a)*vertical[y];
                        Vector3 q = a+(b-a)*horizontal[x+1]+(d-a)*vertical[y];
                        Vector3 r = a+(b-a)*horizontal[x+1]+(d-a)*vertical[y+1];
                        Vector3 s = a+(b-a)*horizontal[x]+(d-a)*vertical[y+1];
                        Quad(p,q,r,s,0,tint,1,treatment);
                    }
            }
            static void AddCut(List<float> values, float value)
            {
                if (value <= .0001f || value >= .9999f) return;
                foreach (float existing in values) if (Mathf.Abs(existing-value) < .0001f) return;
                values.Add(value);
            }
            internal void WallBox(Vector3 center, Vector3 size, Color tint, WallTreatment treatment)
            {
                Vector3 e = size*.5f;
                Vector3[] p = {
                    center+new Vector3(-e.x,-e.y,-e.z),center+new Vector3(e.x,-e.y,-e.z),center+new Vector3(e.x,e.y,-e.z),center+new Vector3(-e.x,e.y,-e.z),
                    center+new Vector3(-e.x,-e.y,e.z),center+new Vector3(e.x,-e.y,e.z),center+new Vector3(e.x,e.y,e.z),center+new Vector3(-e.x,e.y,e.z)
                };
                WallFace(p[1],p[0],p[3],p[2],tint,treatment); WallFace(p[4],p[5],p[6],p[7],tint,treatment);
                WallFace(p[0],p[4],p[7],p[3],tint,treatment); WallFace(p[5],p[1],p[2],p[6],tint,treatment);
                WallFace(p[3],p[7],p[6],p[2],tint,treatment); WallFace(p[0],p[1],p[5],p[4],tint,treatment);
            }
            void RoomBounds(out float minX, out float maxX, out float minZ, out float maxZ)
            {
                bool external = spec.style == 0 || spec.style == 5;
                float cx = external ? -.96f : 0, width = spec.width-.42f-(external ? 1.92f : 0);
                minX = cx-width*.5f; maxX = cx+width*.5f;
                minZ = -(spec.depth-.42f)*.5f; maxZ = -minZ;
            }
            Color RoomColour(Vector3 p, Vector3 normal, Color tint, float baseTone)
            {
                RoomBounds(out float minX,out float maxX,out float minZ,out float maxZ);
                float edge = Mathf.Min(Mathf.Min(p.x-minX,maxX-p.x),Mathf.Min(p.z-minZ,maxZ-p.z));
                float contact = 1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(0,.48f,edge));
                float face = normal.y < 0 ? .84f-.12f*contact : 1-.18f*contact;
                float variation = 1+.018f*Mathf.Sin(p.x*.87f+spec.style)*Mathf.Sin(p.z*.71f);
                // Diffuse sky through the real front window and doorway produces
                // a broad tonal cue on the existing floor vertices.
                float centre = (minX + maxX) * .5f, span = maxX - minX;
                float window = 1 - WallDaylightFade(Mathf.Abs(p.x - (centre + span * .235f)), .25f, Mathf.Max(2.40f, span * .33f));
                float doorway = 1 - WallDaylightFade(Mathf.Abs(p.x - (centre - span * .215f)), .25f, 2.2f);
                float front = Mathf.Max(window, .85f * doorway) * (1 - WallDaylightFade(p.z-minZ, .18f, 3.35f));
                bool upperRoom = p.y >= FloorHeight - .33f;
                float backX = centre + span * (spec.style >= 6 || upperRoom ? -.215f : .215f);
                float fromBack = 1 - WallDaylightFade(maxZ-p.z, .18f, 3.15f);
                float back = (1 - WallDaylightFade(Mathf.Abs(p.x-backX), .35f, 2.55f)) * fromBack;
                float daylight = Mathf.Max(front, .82f * back);
                float roofHeight = FloorHeight * (spec.style >= 5 ? 2 : 1);
                if (p.y >= roofHeight || p.x < minX || p.x > maxX || p.z < minZ || p.z > maxZ)
                    daylight = 0;
                float finish = baseTone * face * variation * (1 + daylight * (normal.y >= 0 ? .19f : .055f));
                // Interior ceiling plaster reflects more ambient light than the
                // floor. Keep exposed soffits and buried slab undersides out of it.
                bool roomCeiling = normal.y < -.9f && p.y > 2.35f && p.y < roofHeight &&
                    p.x >= minX && p.x <= maxX && p.z >= minZ && p.z <= maxZ;
                if (roomCeiling) return Tone(tint, Mathf.Clamp(finish, .68f, 1.10f) * 1.24f);
                return Tone(tint, Mathf.Clamp(finish, .68f, 1.10f));
            }
            static float WallDaylightFade(float value, float start, float end)
            {
                return Mathf.SmoothStep(0, 1, Mathf.InverseLerp(start, end, value));
            }
            void RoomFace(Vector3 a, Vector3 b, Vector3 c, Vector3 d, int material, Color tint, float ao)
            {
                List<float> horizontal = RoomCuts(a,b), vertical = RoomCuts(a,d);
                for (int y = 0; y < vertical.Count-1; y++)
                    for (int x = 0; x < horizontal.Count-1; x++)
                        Quad(a+(b-a)*horizontal[x]+(d-a)*vertical[y],a+(b-a)*horizontal[x+1]+(d-a)*vertical[y],
                            a+(b-a)*horizontal[x+1]+(d-a)*vertical[y+1],a+(b-a)*horizontal[x]+(d-a)*vertical[y+1],material,tint,ao,null,true);
            }
            List<float> RoomCuts(Vector3 from, Vector3 to)
            {
                RoomBounds(out float minX,out float maxX,out float minZ,out float maxZ);
                bool alongX = Mathf.Abs(to.x-from.x) > Mathf.Abs(to.z-from.z);
                float a = alongX ? from.x : from.z, b = alongX ? to.x : to.z;
                float min = alongX ? minX : minZ, max = alongX ? maxX : maxZ;
                var cuts = new List<float> { 0, 1 };
                AddCut(cuts,((min+max)*.5f-a)/(b-a));
                if (lod < 2)
                {
                    float inset = lod == 0 ? .18f : .42f;
                    AddCut(cuts,(min+inset-a)/(b-a)); AddCut(cuts,(max-inset-a)/(b-a));
                    if (lod == 0) { AddCut(cuts,(min+.52f-a)/(b-a)); AddCut(cuts,(max-.52f-a)/(b-a)); }
                }
                cuts.Sort(); return cuts;
            }
            internal void Box(Vector3 center, Vector3 size, Quaternion rotation, int material, Color tint, float ao = 1f, SurfaceRole role = SurfaceRole.General)
            {
                Vector3 e = size * .5f;
                Vector3[] p = {
                    new Vector3(-e.x,-e.y,-e.z), new Vector3(e.x,-e.y,-e.z), new Vector3(e.x,e.y,-e.z), new Vector3(-e.x,e.y,-e.z),
                    new Vector3(-e.x,-e.y,e.z), new Vector3(e.x,-e.y,e.z), new Vector3(e.x,e.y,e.z), new Vector3(-e.x,e.y,e.z)
                };
                for (int i = 0; i < 8; i++) p[i] = center + rotation * p[i];
                bool stair = lod >= 0 && (role == SurfaceRole.StairRamp || role == SurfaceRole.StairTread ||
                    role == SurfaceRole.StairLanding);
                Color side = stair ? new Color(.53f,.56f,.54f) : tint;
                Quad(p[1],p[0],p[3],p[2],material,side,ao);
                Quad(p[4],p[5],p[6],p[7],material,side,ao);
                Quad(p[0],p[4],p[7],p[3],material,side,ao);
                Quad(p[5],p[1],p[2],p[6],material,side,ao);
                bool roomSlab = lod >= 0 && material == 2 && size.y <= .72f && size.x >= 2.5f && size.z >= 2.5f &&
                    Mathf.Abs(rotation.x)+Mathf.Abs(rotation.y)+Mathf.Abs(rotation.z) < .00001f;
                if (roomSlab)
                {
                    // Cool concrete ground floors, slightly warmer upper floors,
                    // and pale soffits read independently of plaster walls.
                    // Keep the same mesh, UV scale and shared Trim material.
                    Color floor = center.y < .1f ? new Color(.65f,.66f,.62f) : new Color(.75f,.71f,.63f);
                    bool timberFloor = spec.style == 2 && center.y < .1f && role != SurfaceRole.FlatRoof;
                    if (timberFloor) floor = new Color(1.31f,1.25f,1.18f);
                    if (role == SurfaceRole.FlatRoof) floor = new Color(.48f,.49f,.46f);
                    Color ceiling = new Color(.94f,.92f,.85f);
                    // The cabin already uses Timber in slot zero for its walls.
                    // The floorboards use that same slot and metre-scale UVs.
                    RoomFace(p[3],p[7],p[6],p[2],timberFloor ? 0 : material,floor,ao);
                    RoomFace(p[0],p[1],p[5],p[4],material,ceiling,ao);
                }
                else if (lod == 0 && role == SurfaceRole.StairTread)
                {
                    // A four-centimetre worn nosing belongs to the existing
                    // tread top; no protrusion or additional collision is added.
                    float split = Mathf.Min(.04f / size.z, .24f);
                    Vector3 a = Vector3.Lerp(p[3],p[7],split), b = Vector3.Lerp(p[2],p[6],split);
                    Quad(p[3],a,b,p[2],material,new Color(.91f,.88f,.80f),1);
                    Quad(a,p[7],p[6],b,material,new Color(.74f,.76f,.72f),ao);
                    Quad(p[0],p[1],p[5],p[4],material,side,ao);
                }
                else
                {
                    Color top = stair ? new Color(.74f,.76f,.72f) : tint;
                    if (role == SurfaceRole.Parapet) top = Color.Lerp(top, new Color(.47f,.49f,.46f), .55f);
                    Quad(p[3],p[7],p[6],p[2],material,top,ao);
                    Quad(p[0],p[1],p[5],p[4],material,side,ao);
                }
            }
            internal Mesh Finish(string name, bool collision, bool mergeBrickMaterials = false)
            {
                var mesh = new Mesh { name = name, indexFormat = positions.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
                mesh.SetVertices(positions); mesh.SetUVs(0, uv); mesh.SetColors(colors);
                if (collision)
                {
                    var all = new List<int>(); foreach (var list in triangles) all.AddRange(list);
                    mesh.SetTriangles(all, 0);
                }
                else if (mergeBrickMaterials)
                {
                    // The wall and roof use the same brick material for this
                    // style. Keep their vertices and attributes, sharing one draw.
                    var brick = new List<int>(triangles[0]);
                    brick.AddRange(triangles[1]);
                    mesh.subMeshCount = 2;
                    mesh.SetTriangles(brick, 0);
                    mesh.SetTriangles(triangles[2], 1);
                }
                else
                {
                    mesh.subMeshCount = 3;
                    for (int i = 0; i < 3; i++) mesh.SetTriangles(triangles[i], i);
                }
                mesh.RecalculateNormals(); mesh.RecalculateTangents(); mesh.RecalculateBounds();
                return mesh;
            }
        }
        sealed class Builder
        {
            internal readonly Specification spec;
            internal readonly Surface[] visual;
            internal readonly Surface collision;
            internal readonly List<Solid> solids = new List<Solid>();
            internal readonly List<Aperture> apertures = new List<Aperture>();
            internal readonly List<StairRoute> routes = new List<StairRoute>();
            internal readonly List<TraversalRoute> traversal = new List<TraversalRoute>();
            internal readonly Color wall, roof, trim = new Color(.77f,.74f,.67f);
            internal readonly Color frame, roofFrame;
            internal int FrameMaterial { get { return spec.style == 2 ? 0 : 2; } }
            internal Builder(Specification s)
            {
                spec = s; visual = new[] { new Surface(s,0), new Surface(s,1), new Surface(s,2) }; collision = new Surface(s);
                Color[] palette = { new Color(.88f,.84f,.72f), new Color(.80f,.67f,.51f), new Color(.64f,.66f,.60f), new Color(.77f,.72f,.64f), new Color(.64f,.76f,.76f), new Color(.77f,.83f,.76f), new Color(.65f,.76f,.83f), new Color(.85f,.74f,.60f) };
                Color[] pigments = { new Color(.91f,.87f,.77f), new Color(.69f,.79f,.76f), new Color(.82f,.65f,.52f), new Color(.67f,.74f,.83f), new Color(.87f,.79f,.62f), new Color(.76f,.80f,.70f) };
                int variant = s.variant % pigments.Length;
                wall = Color.Lerp(palette[s.style],pigments[variant],s.style == 2 ? .08f : .34f);
                roof = Color.Lerp(new Color(.64f,.57f,.49f),new Color(.48f,.53f,.55f),(variant % 3) * .25f);
                // Timber framing shares the actual timber surface. Plaster frames
                // compensate for the darker shared concrete material without a new material.
                frame = s.style == 2 ? new Color(.79f,.74f,.66f) : new Color(.98f,.97f,.93f);
                roofFrame = s.style == 2 ? new Color(.46f,.44f,.38f) : new Color(.56f,.59f,.58f);
            }
            internal void Box(Vector3 center, Vector3 size, int material, bool solid = true, int maxLod = 2,
                Quaternion rotation = default(Quaternion), float ao = 1f, Color? color = null,
                WallTreatment treatment = null, SurfaceRole role = SurfaceRole.General,
                Vector3 visualMinInset = default, Vector3 visualMaxInset = default)
            {
                if (size.x < .001f || size.y < .001f || size.z < .001f) return;
                // Quaternion == compares orientation using a dot product; the
                // all-zero optional-argument sentinel does not equal itself.
                if (rotation.x == 0f && rotation.y == 0f && rotation.z == 0f && rotation.w == 0f)
                    rotation = Quaternion.identity;
                // A far LOD must never hide a persistent physical or ballistic obstacle.
                if (solid) maxLod = 2;
                Color tint = color ?? (material == 0 ? wall : material == 1 ? roof : trim);
                Vector3 visualSize = size - visualMinInset - visualMaxInset;
                Vector3 visualCenter = center + rotation * ((visualMinInset - visualMaxInset) * .5f);
                for (int i = 0; i <= maxLod; i++)
                    if (treatment == null)
                    {
                        // Near treads conceal the inset ramp stringer. Keep the
                        // far ramp flush with the full-width collision envelope.
                        Vector3 lodSize = i == 0 && role == SurfaceRole.StairRamp
                            ? visualSize - Vector3.right * .02f : visualSize;
                        visual[i].Box(visualCenter, lodSize, rotation, material, tint, ao, role);
                    }
                    else visual[i].WallBox(center,size,tint,treatment);
                if (!solid) return;
                collision.Box(center, size, rotation, 0, Color.white);
                solids.Add(new Solid { center = spec.localOrigin + center / spec.scale, size = size / spec.scale, rotation = rotation });
            }
            internal void Beam(Vector3 from, Vector3 to, float width, float thickness, int material, bool solid, int maxLod = 1, Color? color = null)
            {
                Vector3 delta = to - from;
                Box((from + to) * .5f, new Vector3(width, thickness, delta.magnitude), material, solid, maxLod, Quaternion.LookRotation(delta, Vector3.up),1,color);
            }
            internal void Route(string kind, float width, params Vector3[] points)
            {
                var local = new Vector3[points.Length];
                for (int i = 0; i < points.Length; i++) local[i] = spec.localOrigin + points[i] / spec.scale;
                traversal.Add(new TraversalRoute { kind = kind, points = local, clearWidth = width / spec.scale });
            }
            internal void Ramp(Vector3 from, Vector3 to, float width, string kind, bool addRoute = true)
            {
                const float thickness = .14f;
                Vector3 delta = to - from;
                Quaternion rotation = Quaternion.LookRotation(delta, Vector3.up);
                Vector3 center = (from + to) * .5f - rotation * Vector3.up * (thickness * .5f);
                // Overlap the real solid by 2cm at each end. Native support rays
                // at a route endpoint must hit the ramp plane or its landing,
                // not the sloping end cap selected at a coincident face seam.
                Box(center, new Vector3(width, thickness, delta.magnitude + .04f), 2, true, 2, rotation, .92f,
                    role: addRoute ? SurfaceRole.StairRamp : SurfaceRole.General,
                    visualMaxInset: Vector3.forward * .02f);
                float rise = Mathf.Abs(delta.y), run = new Vector2(delta.x, delta.z).magnitude;
                if (addRoute)
                {
                    int steps = Mathf.CeilToInt(rise / .155f);
                    Vector3 horizontal = new Vector3(delta.x, 0, delta.z).normalized;
                    Quaternion stepRotation = Quaternion.LookRotation(horizontal);
                    float treadHeight = rise / Mathf.Max(steps, 1) + .02f;
                    for (int i = 0; i < steps; i++)
                    {
                        float t = (i + .5f) / steps;
                        Vector3 p = Vector3.Lerp(from, to, t);
                        p.y = from.y + delta.y * ((i + 1f) / steps) - treadHeight * .5f;
                        Box(p, new Vector3(width, treadHeight, run / steps), 2, false, 0, stepRotation, .95f,
                            role: SurfaceRole.StairTread);
                    }
                    routes.Add(new StairRoute {
                        kind = kind, clearWidth = width, slopeDegrees = Mathf.Atan2(rise, run) * Mathf.Rad2Deg,
                        maximumVisualRiser = steps == 0 ? 0 : rise / steps,
                        points = new[] { spec.localOrigin + from / spec.scale, spec.localOrigin + to / spec.scale }
                    });
                }
            }
            internal void Wall(Vector3 center, float length, float floorY, Opening[] openings, bool alongX, bool frames, float outward = 0)
            {
                const float thick = .26f;
                var treatment = new WallTreatment(center,length,floorY,alongX,outward,openings,spec.style,spec.variant);
                var cuts = new List<float> { -length * .5f, length * .5f };
                foreach (var hole in openings) { cuts.Add(Mathf.Clamp(hole.center - hole.width * .5f, -length * .5f, length * .5f)); cuts.Add(Mathf.Clamp(hole.center + hole.width * .5f, -length * .5f, length * .5f)); }
                cuts.Sort();
                for (int i = 0; i < cuts.Count - 1; i++)
                {
                    float a = cuts[i], b = cuts[i + 1], mid = (a + b) * .5f;
                    if (b - a < .005f) continue;
                    bool found = false;
                    foreach (var hole in openings)
                    {
                        if (mid <= hole.center - hole.width * .5f + .001f || mid >= hole.center + hole.width * .5f - .001f) continue;
                        Segment(a,b,0,hole.sill); Segment(a,b,hole.sill + hole.height,FloorHeight);
                        found = true; break;
                    }
                    if (!found) Segment(a,b,0,FloorHeight);
                }
                foreach (var hole in openings)
                {
                    Vector3 p = center + (alongX ? Vector3.right : Vector3.forward) * hole.center;
                    p.y = floorY + hole.sill + hole.height * .5f;
                    apertures.Add(new Aperture { kind = hole.kind, center = spec.localOrigin + p / spec.scale, size = new Vector3(hole.width, hole.height, thick) / spec.scale, rotation = alongX ? Quaternion.identity : Quaternion.Euler(0,90,0) });
                    if (!frames || hole.kind == "ruin_breach") continue;
                    // Frames are wholly outside the clear opening; no panel or glass is generated.
                    float frameWidth = .09f, lintelHeight = .14f;
                    Vector3 lintel = p + Vector3.up * (hole.height * .5f + lintelHeight * .5f);
                    Vector3 exterior = (alongX ? Vector3.forward : Vector3.right) * outward;
                    float projection = spec.style == 0 || spec.style == 4 || spec.style == 5 || spec.style == 7 ? .48f : .38f;
                    Box(lintel + exterior * .05f, alongX ? new Vector3(hole.width + frameWidth * 2,lintelHeight,projection) : new Vector3(projection,lintelHeight,hole.width + frameWidth * 2), FrameMaterial, false, 1, default(Quaternion), .98f,frame);
                    foreach (float sign in new[] { -1f, 1f })
                    {
                        Vector3 jamb = p + (alongX ? Vector3.right : Vector3.forward) * sign * (hole.width * .5f + frameWidth * .5f);
                        Color jambTint = spec.style == 2 ? frame : new Color(.74f,.76f,.70f);
                        Box(jamb + exterior * .035f, alongX ? new Vector3(frameWidth,hole.height,.38f) : new Vector3(.38f,hole.height,frameWidth),
                            FrameMaterial, false, 0, default(Quaternion), .98f,jambTint);
                    }
                    if (hole.sill > .1f)
                    {
                        Color sill = spec.style == 2 ? Tone(frame, .78f) : new Color(.78f,.73f,.62f);
                        Box(p - Vector3.up * (hole.height * .5f + .04f) + exterior * .04f,
                            alongX ? new Vector3(hole.width + .22f,.08f,.54f) : new Vector3(.54f,.08f,hole.width + .22f),
                            FrameMaterial, false, 1, color: sill);
                    }
                }
                void Segment(float a, float b, float low, float high)
                {
                    if (high - low < .005f) return;
                    Vector3 p = center + (alongX ? Vector3.right : Vector3.forward) * ((a + b) * .5f);
                    p.y = floorY + (low + high) * .5f;
                    Box(p, alongX ? new Vector3(b - a, high - low, thick) : new Vector3(thick, high - low, b - a), 0,treatment:treatment);
                }
            }
        }

        /// <summary>Exterior stair start in world metres relative to the footprint/floor centre; sample terrain here.</summary>
        public static Vector3 StairFoot(float width, float depth, int style)
        {
            if (style != 0 && style != 5) throw new ArgumentOutOfRangeException(nameof(style));
            return new Vector3((width-.42f)*.5f-.91f,0,(depth-.42f)*.5f-7.47f);
        }
        public static Result Build(Specification spec, bool mergeBrickMaterials = false)
        {
            if (spec == null || !Finite(spec.width) || !Finite(spec.depth) || !Finite(spec.scale) || !Finite(spec.localOrigin.x) || !Finite(spec.localOrigin.y) || !Finite(spec.localOrigin.z) || !Finite(spec.frontGround) || !Finite(spec.backGround) || !Finite(spec.stairGround) || spec.style < 0 || spec.style >= Styles.Length || spec.variant < 0 || spec.variant > 5 || spec.width < 6.0f || spec.depth < 6.0f || spec.scale <= 0)
                throw new InvalidOperationException("House recipe requires a positive, at least 6 x 6 metre footprint.");
            var b = new Builder(spec);
            float fullW = spec.width - .42f, d = spec.depth - .42f;
            bool external = spec.style == 0 || spec.style == 5, two = spec.style >= 5, ruined = spec.style == BreachedMasonryStyle;
            float w = fullW - (external ? 1.92f : 0), cx = external ? -.96f : 0;
            if (external && (d < 7.6f || w < 5.5f)) throw new InvalidOperationException("Exterior stair recipe needs depth >= 8.02 m and width >= 7.84 m.");
            int floors = two ? 2 : 1;
            float doorX = cx - w * .215f;
            float windowWidth = spec.style == 1 || spec.style == 4 || spec.variant % 2 == 1 ? 1.50f : 1.40f;
            float backDoor = (two && !external ? -1f : 1f) * w * .215f;
            // Ground slab remains continuous. Upper slab is split around real stairwell voids.
            b.Box(new Vector3(cx,-.35f,0), new Vector3(w,.70f,d),2);
            // Foundation plinth follows the wall solids, never across either open exit.
            for (int floor = 0; floor < floors; floor++)
            {
                float y = floor * FloorHeight;
                Opening[] front = { new Opening(-w * .215f,DoorWidth,0,DoorHeight,"doorway"), new Opening(w * .235f,windowWidth,WindowSill,WindowHeight,"window") };
                Opening[] back = two && !external ? new[] { new Opening(backDoor,DoorWidth,0,DoorHeight,"doorway") } : new[] { new Opening(backDoor,DoorWidth,0,DoorHeight,"doorway"), new Opening(-w * .235f,windowWidth,WindowSill,WindowHeight,"window") };
                if (floor == 1)
                {
                    front = new[] { new Opening(-w*.215f,DoorWidth,0,DoorHeight,"balcony_exit"), new Opening(w*.235f,windowWidth,WindowSill,WindowHeight,"window") };
                    back = new[] { new Opening(-w*.235f,windowWidth,WindowSill,WindowHeight,"window"), new Opening(w*.235f,windowWidth,WindowSill,WindowHeight,"window") };
                    if (!external) back = new[] { new Opening(-w*.5f+1.25f,windowWidth,WindowSill,WindowHeight,"window") };
                }
                if (ruined) back = new[] { new Opening(w*.215f,DoorWidth,0,DoorHeight,"doorway"), new Opening(-w*.5f+.95f,1.9f,0,FloorHeight,"ruin_breach") };
                Opening[] sides = d >= 8.0f ? new[] { new Opening(-d*.24f,windowWidth,WindowSill,WindowHeight,"window"), new Opening(d*.24f,windowWidth,WindowSill,WindowHeight,"window") } : new[] { new Opening(0,windowWidth,WindowSill,WindowHeight,"window") };
                b.Wall(new Vector3(cx,0,-d*.5f),w,y,front,true,true,-1);
                b.Wall(new Vector3(cx,0,d*.5f),w,y,back,true,true,1);
                Opening[] left = ruined ? new[] { new Opening(d*.5f-.95f,1.9f,0,FloorHeight,"ruin_breach"), new Opening(-d*.24f,windowWidth,WindowSill,WindowHeight,"window") } : sides;
                b.Wall(new Vector3(cx-w*.5f,0,0),d,y,left,false,true,-1);
                Opening[] right = sides;
                if (external && floor == 0) right = Array.Empty<Opening>();
                if (two && !external) right = new[] { new Opening(-d*.24f,windowWidth,WindowSill,WindowHeight,"window") };
                if (external && floor == 1) right = new[] { new Opening(d*.5f-.94f,1.72f,0,2.70f,"stair_exit"), new Opening(-d*.24f,windowWidth,WindowSill,WindowHeight,"window") };
                b.Wall(new Vector3(cx+w*.5f,0,0),d,y,right,false,true,1);
            }
            // Entry aprons are smooth, terrain-matched ramps; no lip greater than a player step.
            b.Ramp(new Vector3(doorX,spec.frontGround-.015f,-d*.5f-1.10f), new Vector3(doorX,0,-d*.5f+.20f),2.30f,"entry",false);
            b.Ramp(new Vector3(cx+backDoor,spec.backGround-.015f,d*.5f+1.10f), new Vector3(cx+backDoor,0,d*.5f-.20f),2.30f,"entry",false);
            b.Route("front_entry",DoorWidth,new Vector3(doorX,spec.frontGround,-d*.5f-1.10f),new Vector3(doorX,0,-d*.5f+.20f),new Vector3(doorX,0,-d*.5f+1.35f));
            b.Route("back_entry",DoorWidth,new Vector3(cx+backDoor,spec.backGround,d*.5f+1.10f),new Vector3(cx+backDoor,0,d*.5f-.20f),new Vector3(cx+backDoor,0,d*.5f-1.35f));
            if (w >= 10.5f && d >= 8f && spec.style != 2 && spec.style != 3)
                for (int floor = 0; floor < floors; floor++)
                    b.Wall(new Vector3(cx-w*.25f,0,d*.12f),w*.5f,floor*FloorHeight,new[] { new Opening(0,InteriorDoorWidth,0,DoorHeight,"interior_passage") },true,true);
            // Low, broken-up foundation courses and corner piers establish contact without sealing openings.
            for (int side = -1; side <= 1; side += 2)
            {
                // The course overlaps the slab beneath the side wall. Recess its
                // top by 16 mm so the two upward faces never share the floor plane.
                b.Box(new Vector3(cx + side*(w*.5f-.08f),-.208f,0),new Vector3(.35f,.384f,d-.24f),2,false,1,
                    default(Quaternion),.92f,new Color(.38f,.36f,.32f));
                if (!ruined || side > 0)
                    b.Box(new Vector3(cx+side*(w*.5f-.03f),FloorHeight*floors*.5f,-d*.5f),new Vector3(.16f,FloorHeight*floors,.33f),b.FrameMaterial,false,0,default(Quaternion),.98f,b.frame);
            }
            float roofY = floors * FloorHeight;
            if (external)
            {
                float level = two ? FloorHeight : FloorHeight+.11f;
                float x = fullW*.5f-.91f, startZ = d*.5f-7.47f, endZ = d*.5f-1.72f;
                b.Ramp(new Vector3(x,spec.stairGround,startZ),new Vector3(x,level,endZ),1.68f,two ? "exterior_straight" : "exterior_roof");
                b.Box(new Vector3(x,level-.10f,d*.5f-.90f),new Vector3(1.82f,.20f,1.64f),2,
                    role: SurfaceRole.StairLanding, visualMinInset: two ? Vector3.zero : Vector3.right * .03f);
                b.Route(two ? "exterior_stairs" : "roof_stairs",1.68f,new Vector3(x,spec.stairGround,startZ),new Vector3(x,level,endZ),new Vector3(x,level,d*.5f-.94f),new Vector3(cx+w*.5f-.85f,level,d*.5f-.94f));
                b.Beam(new Vector3(x+.88f,spec.stairGround+.94f,startZ),new Vector3(x+.88f,level+.94f,endZ),.065f,.065f,2,false);
            }
            if (two)
            {
                if (external)
                {
                    b.Box(new Vector3(cx,FloorHeight-.10f,0),new Vector3(w,.20f,d),2);
                }
                else
                {
                    float cutX = spec.style == 6 ? 4.58f : 3.72f, cutD = 4.58f;
                    // Three rectangles exactly tile the slab except for the stairwell.
                    float minX = cx-w*.5f, maxX = cx+w*.5f, minZ = -d*.5f, maxZ = d*.5f;
                    float holeX = maxX-cutX, holeZ = maxZ-cutD;
                    b.Box(new Vector3((minX+holeX)*.5f,FloorHeight-.10f,0),new Vector3(holeX-minX,.20f,d),2);
                    b.Box(new Vector3((holeX+maxX)*.5f,FloorHeight-.10f,(minZ+holeZ)*.5f),new Vector3(cutX,.20f,holeZ-minZ),2);
                    float x = maxX-.99f, z0 = maxZ-4.53f, z1 = maxZ-1.88f;
                    b.Ramp(new Vector3(x,0,z0),new Vector3(x,FloorHeight*.5f,z1),1.62f,spec.style == 6 ? "interior_L_lower" : "interior_U_lower");
                    if (spec.style == 6)
                    {
                        b.Box(new Vector3(maxX-.99f,FloorHeight*.5f-.10f,maxZ-.99f),new Vector3(1.78f,.20f,1.78f),2,role:SurfaceRole.StairLanding);
                        b.Ramp(new Vector3(maxX-1.88f,FloorHeight*.5f,maxZ-.99f),new Vector3(maxX-4.53f,FloorHeight,maxZ-.99f),1.62f,"interior_L_upper");
                        float landingX = maxX - 4.87f;
                        b.Box(new Vector3(landingX,FloorHeight-.10f,maxZ-.99f),new Vector3(.72f,.20f,1.78f),2,
                            role: SurfaceRole.StairLanding, visualMinInset: Vector3.right * (holeX - landingX + .36f),
                            visualMaxInset: Vector3.right * .02f);
                        b.Route("interior_L_stairs",1.62f,new Vector3(x,0,z0),new Vector3(x,FloorHeight*.5f,z1),new Vector3(x,FloorHeight*.5f,maxZ-.99f),new Vector3(maxX-1.88f,FloorHeight*.5f,maxZ-.99f),new Vector3(maxX-4.53f,FloorHeight,maxZ-.99f),new Vector3(maxX-4.95f,FloorHeight,maxZ-.99f));
                    }
                    else
                    {
                        b.Box(new Vector3(maxX-1.88f,FloorHeight*.5f-.10f,maxZ-.99f),new Vector3(3.56f,.20f,1.78f),2,role:SurfaceRole.StairLanding);
                        b.Ramp(new Vector3(maxX-2.77f,FloorHeight*.5f,z1),new Vector3(maxX-2.77f,FloorHeight,z0),1.62f,"interior_U_upper");
                        float landingZ = z0 - .35f;
                        b.Box(new Vector3(maxX-2.77f,FloorHeight-.10f,landingZ),new Vector3(1.78f,.20f,.72f),2,
                            role: SurfaceRole.StairLanding, visualMinInset: Vector3.forward * (holeZ - landingZ + .36f),
                            visualMaxInset: Vector3.forward * .01f);
                        b.Route("interior_U_stairs",1.62f,new Vector3(x,0,z0),new Vector3(x,FloorHeight*.5f,z1),new Vector3(x,FloorHeight*.5f,maxZ-.99f),new Vector3(maxX-2.77f,FloorHeight*.5f,maxZ-.99f),new Vector3(maxX-2.77f,FloorHeight*.5f,z1),new Vector3(maxX-2.77f,FloorHeight,z0),new Vector3(maxX-2.77f,FloorHeight,z0-.42f));
                    }
                }
                // Join the visible surfaces at their seam while retaining the
                // overlapping supports used by the native movement routes.
                b.Box(new Vector3(doorX,FloorHeight-.10f,-d*.5f-.62f),new Vector3(3.25f,.20f,1.34f),2,
                    visualMaxInset:Vector3.forward*.05f);
                b.Box(new Vector3(doorX,FloorHeight+.42f,-d*.5f-1.25f),new Vector3(3.25f,.84f,.16f),0);
                foreach (float sign in new[] {-1f,1f})
                    b.Box(new Vector3(doorX+sign*1.56f,FloorHeight+.42f,-d*.5f-.62f),new Vector3(.14f,.84f,1.20f),0,
                        visualMinInset:Vector3.forward*.05f);
                // A real coping profile gives the balcony a substantial edge.
                // All three caps are solid at every LOD and sit above the guard,
                // beyond the room-to-balcony walk line and its shoulder envelope.
                b.Box(new Vector3(doorX,FloorHeight+.89f,-d*.5f-1.25f),new Vector3(3.39f,.10f,.27f),2,color:b.roofFrame);
                foreach (float sign in new[] {-1f,1f})
                    b.Box(new Vector3(doorX+sign*1.56f,FloorHeight+.89f,-d*.5f-.62f),new Vector3(.25f,.10f,1.18f),2,
                        color:b.roofFrame,visualMinInset:Vector3.forward*.095f);
                if (spec.style == 6)
                {
                    // Masonry brackets support the farmhouse balcony from the
                    // facade. Their underside is well above the domestic door;
                    // their side position keeps both entry shoulder paths clear.
                    foreach (float sign in new[] {-1f,1f})
                        b.Beam(new Vector3(doorX+sign*1.47f,2.42f,-d*.5f-.16f),
                            new Vector3(doorX+sign*1.47f,FloorHeight-.18f,-d*.5f-1.12f),.20f,.20f,2,true,2,b.roofFrame);
                }
                else
                {
                    // Two continuous piers carry a shaded loggia. This changes
                    // the silhouette and room depth, not the balcony floor or
                    // stair route. Paired piers leave a 2.78 m central approach.
                    float top = FloorHeight + 2.48f;
                    foreach (float sign in new[] {-1f,1f}) PorchPost(doorX+sign*1.50f,-d*.5f-1.16f,top,.22f,b.frame);
                    b.Box(new Vector3(doorX,top+.09f,-d*.5f-.65f),new Vector3(3.38f,.18f,1.43f),2,color:b.roofFrame);
                }
                // The narrow stucco floor band lies wholly above the tallest
                // 2.80 m ground window and below the upper floor. It never spans
                // an aperture and its 2 cm projection is ornament, not cover.
                foreach (float sign in new[] {-1f,1f})
                {
                    b.Box(new Vector3(cx,FloorHeight-.165f,sign*(d*.5f+.13f)),new Vector3(w+.30f,.13f,.04f),2,false,1,default(Quaternion),.98f,new Color(.92f,.92f,.89f));
                    b.Box(new Vector3(cx+sign*(w*.5f+.13f),FloorHeight-.165f,0),new Vector3(.04f,.13f,d+.22f),2,false,1,default(Quaternion),.98f,new Color(.92f,.92f,.89f));
                }
            }
            bool pitched = spec.style == 1 || spec.style == 2 || spec.style == 4 || spec.style == 6;
            if (pitched)
            {
                // The ceiling and every validated route remain fixed. Distinct
                // roof pitches and real edge thickness supply the silhouette.
                b.Box(new Vector3(cx,roofY+.02f,0),spec.style == 6 ? new Vector3(w+.26f,.18f,d+.26f) : new Vector3(w+.24f,.16f,d+.24f),2);
                float pitch = (spec.style == 2 ? 38f : spec.style == 1 ? 27f : spec.style == 6 ? 24f : 22f)*Mathf.Deg2Rad;
                const float overhang = .42f, skin = .18f;
                float half = w*.5f+overhang, eaveY = roofY+.16f, peak = eaveY+half*Mathf.Tan(pitch);
                b.Beam(new Vector3(cx-half,eaveY,0),new Vector3(cx,peak,0),d+.82f,skin,1,true,2);
                b.Beam(new Vector3(cx,peak,0),new Vector3(cx+half,eaveY,0),d+.82f,skin,1,true,2);
                // Each pitched solid has a matching visible form at every LOD.
                // Side fascia, enclosed soffit, front/back bargeboards and ridge
                // are simple shared-material boxes, not a second draw overlay.
                foreach (float side in new[] {-1f,1f})
                {
                    b.Box(new Vector3(cx+side*(half-.01f),eaveY-.105f,0),new Vector3(.13f,.24f,d+.88f),b.FrameMaterial,true,2,default(Quaternion),1,b.roofFrame);
                    b.Box(new Vector3(cx+side*(w*.5f+.2325f),roofY+.08f,0),new Vector3(.245f,.10f,d+.62f),b.FrameMaterial,true,2,default(Quaternion),.94f,b.roofFrame);
                    float z = side*(d*.5f+.40f);
                    b.Beam(new Vector3(cx-half,eaveY-.045f,z),new Vector3(cx,peak-.045f,z),.13f,.20f,b.FrameMaterial,true,2,b.roofFrame);
                    b.Beam(new Vector3(cx,peak-.045f,z),new Vector3(cx+half,eaveY-.045f,z),.13f,.20f,b.FrameMaterial,true,2,b.roofFrame);
                }
                b.Box(new Vector3(cx,peak+.04f,0),new Vector3(.27f,.20f,d+.94f),1,true,2,default(Quaternion),1,Tone(b.roof,1.08f));
                // Fit the gable to the actual underside of the thicker roof,
                // rather than leaving a sky slit along its steeper edge.
                float underside = skin/(2*Mathf.Cos(pitch));
                float gableBase = eaveY+overhang*Mathf.Tan(pitch)-underside;
                foreach (float side in new[] {-1f,1f})
                    b.Box(new Vector3(cx,(roofY+gableBase)*.5f,side*d*.5f),new Vector3(w,gableBase-roofY+.02f,.26f),0,true,2,default(Quaternion),1,Tone(b.wall,.90f));
                for (int lod = 0; lod < 3; lod++)
                {
                    Vector3 a = new Vector3(cx-w*.5f,gableBase,-d*.5f), c = new Vector3(cx,peak-underside,-d*.5f), e = new Vector3(cx+w*.5f,gableBase,-d*.5f);
                    b.visual[lod].Gable(a,c,e,b.wall);
                    a.z = c.z = e.z = d*.5f;
                    b.visual[lod].Gable(e,c,a,b.wall);
                }
            }
            else
            {
                float roofWidth = ruined ? w-1.95f : w;
                float roofCx = ruined ? cx+.975f : cx;
                b.Box(new Vector3(roofCx,roofY+.02f,0),new Vector3(roofWidth+.26f,.18f,d+.26f),2,
                    role: SurfaceRole.FlatRoof);
                if (!ruined) b.Box(new Vector3(cx,roofY+.38f,-d*.5f),new Vector3(w+.12f,.72f,.22f),0,
                    role: SurfaceRole.Parapet);
                else
                {
                    // Stepped surviving masonry makes the missing corner read
                    // as damage in silhouette. Each remaining piece still has
                    // native and analytic collision; the 1.90 m breach stays open.
                    float edge = cx-w*.5f-.06f;
                    float a = (w+.12f)*.18f, c = (w+.12f)*.16f, middle = w+.12f-a-c;
                    b.Box(new Vector3(edge+a*.5f,roofY+.18f,-d*.5f),new Vector3(a,.32f,.22f),0);
                    b.Box(new Vector3(edge+a+middle*.5f,roofY+.38f,-d*.5f),new Vector3(middle,.72f,.22f),0);
                    b.Box(new Vector3(edge+a+middle+c*.5f,roofY+.27f,-d*.5f),new Vector3(c,.50f,.22f),0);
                }
                b.Box(new Vector3(roofCx,roofY+.38f,d*.5f),new Vector3(roofWidth+.12f,.72f,.22f),0,
                    role: SurfaceRole.Parapet);
                if (!ruined) b.Box(new Vector3(cx-w*.5f,roofY+.38f,0),new Vector3(.22f,.72f,d),0,
                    role: SurfaceRole.Parapet);
                if (spec.style == 0)
                {
                    float gapStart = d*.5f-1.80f, gapEnd = d*.5f-.08f;
                    b.Box(new Vector3(cx+w*.5f,roofY+.38f,(-d*.5f+gapStart)*.5f),new Vector3(.22f,.72f,gapStart+d*.5f),0);
                    b.Box(new Vector3(cx+w*.5f,roofY+.38f,(gapEnd+d*.5f)*.5f),new Vector3(.22f,.72f,d*.5f-gapEnd),0);
                    b.apertures.Add(new Aperture { kind = "roof_exit", center = spec.localOrigin+new Vector3(cx+w*.5f,roofY+.11f+1.35f,d*.5f-.94f)/spec.scale, size = new Vector3(1.72f,2.70f,.26f)/spec.scale, rotation = Quaternion.Euler(0,90,0) });
                }
                else b.Box(new Vector3(cx+w*.5f,roofY+.38f,0),new Vector3(.22f,.72f,d),0,
                    role: SurfaceRole.Parapet);
                if (!ruined) b.Box(new Vector3(cx,roofY+.77f,-d*.5f),new Vector3(w+.22f,.08f,.34f),2,false,1,color:b.roofFrame);
                b.Box(new Vector3(roofCx,roofY+.77f,d*.5f),new Vector3(roofWidth+.22f,.08f,.34f),2,false,1,color:b.roofFrame);
            }
            // Construction families share materials but have different roof
            // shapes and load-bearing supports. No porch roof spans a window
            // vault's swept standing-capsule volume.
            if (spec.style == 0)
            {
                b.Box(new Vector3(doorX,2.58f,-d*.5f-.67f),new Vector3(2.72f,.18f,1.40f),2,color:b.roofFrame);
                foreach (float side in new[] {-1f,1f}) PorchPost(doorX+side*1.23f,-d*.5f-1.22f,2.49f,.20f,b.frame);
            }
            else if (spec.style == 1)
            {
                // A compact tiled gable shelters the farmhouse entrance. Its
                // lower pitch is visibly independent of the taller main roof.
                float front = -d*.5f-.72f, eave = 2.54f, peak = 3.12f;
                b.Beam(new Vector3(doorX-1.36f,eave,front),new Vector3(doorX,peak,front),1.43f,.14f,1,true,2,b.roof);
                b.Beam(new Vector3(doorX,peak,front),new Vector3(doorX+1.36f,eave,front),1.43f,.14f,1,true,2,b.roof);
                b.Box(new Vector3(doorX,2.45f,-d*.5f-1.29f),new Vector3(2.58f,.16f,.18f),2,color:b.roofFrame);
                foreach (float side in new[] {-1f,1f}) PorchPost(doorX+side*1.22f,-d*.5f-1.29f,2.37f,.20f,b.frame);
                foreach (float side in new[] {-1f,1f})
                    b.Beam(new Vector3(doorX+side*1.36f,eave-.035f,-d*.5f-1.44f),new Vector3(doorX,peak-.035f,-d*.5f-1.44f),.09f,.12f,2,false,1,b.roofFrame);
            }
            else if (spec.style == 2 || spec.style == 4)
            {
                // The timber cabin has a short lean-to; the cottage extends
                // the same structural language asymmetrically toward its corner.
                float left = spec.style == 4 ? cx-w*.5f+.10f : doorX-1.30f;
                float right = doorX+1.30f, middle = (left+right)*.5f;
                int supportMaterial = spec.style == 2 ? 0 : 2;
                Color support = spec.style == 2 ? b.roofFrame : b.frame;
                b.Beam(new Vector3(middle,2.54f,-d*.5f-1.32f),new Vector3(middle,2.83f,-d*.5f+.02f),right-left+.16f,.16f,1,true,2,b.roof);
                b.Box(new Vector3(middle,2.43f,-d*.5f-1.23f),new Vector3(right-left,.18f,.18f),supportMaterial,color:support);
                PorchPost(left+.09f,-d*.5f-1.23f,2.34f,.18f,support,supportMaterial);
                PorchPost(right-.09f,-d*.5f-1.23f,2.34f,.18f,support,supportMaterial);
            }
            if (spec.style == 2)
            {
                // Broad vertical battens, not per-plank geometry; texture carries the micro-detail.
                for (int side = -1; side <= 1; side += 2)
                    for (int i = 0; i < 5; i++) b.Box(new Vector3(cx+side*(w*.5f+.025f),1.35f,-d*.42f+i*d*.21f),new Vector3(.065f,2.70f,.07f),0,false,0,default(Quaternion),.96f,b.frame);
            }
            if (ruined)
            {
                // Exposed staggered bricks sit on the surviving edge, outside the clear breach.
                for (int i = 0; i < 12; i++)
                {
                    float y = .12f+i*.225f;
                    b.Box(new Vector3(cx-w*.5f+1.97f+(i%2)*.025f,y,d*.5f+.025f),new Vector3(.16f,.18f,.31f),1,false,0,default(Quaternion),.86f,new Color(.85f,.75f,.65f));
                }
                b.Box(new Vector3(cx-w*.5f+.23f,.36f,d*.5f-2.12f),new Vector3(.46f,.72f,.45f),0,true,2);
            }
            void PorchPost(float x, float z, float top, float width, Color tint, int material = 2)
            {
                float bottom = Mathf.Min(-.16f,spec.frontGround-.10f);
                b.Box(new Vector3(x,(top+bottom)*.5f,z),new Vector3(width,top-bottom,width),material,color:tint);
            }
            // LOD2 retains every wall aperture, slab hole and ramp; only surface ornament is removed.
            var result = new Result { levels = new Mesh[3], triangles = new int[3], solids = b.solids.ToArray(), apertures = b.apertures.ToArray(), stairs = b.routes.ToArray(), traversalRoutes = b.traversal.ToArray() };
            for (int lod = 0; lod < 3; lod++)
            {
                Mesh mesh = b.visual[lod].Finish("BRH_" + Styles[spec.style] + "_LOD" + lod,
                    false, mergeBrickMaterials && ruined);
                result.levels[lod] = mesh;
                for (int submesh = 0; submesh < mesh.subMeshCount; submesh++)
                    result.triangles[lod] += (int)mesh.GetIndexCount(submesh) / 3;
            }
            result.collision = b.collision.Finish("BRH_" + Styles[spec.style] + "_Collision",true);
            result.bounds = result.levels[0].bounds;
            Validate(result);
            try { result.ambientVisibility = AarisArchitectureAmbientVisibility.Bake(result.levels, spec.localOrigin, spec.scale); }
            catch { Destroy(result); throw; }
            return result;
        }
        static Color Tone(Color color, float value) { return new Color(color.r*value,color.g*value,color.b*value,1); }
        static bool Finite(float value) { return !float.IsNaN(value) && !float.IsInfinity(value); }
        static void Validate(Result result)
        {
            if (result.solids.Length > 192 || result.triangles[0] > 8000 || result.triangles[1] > 3000 || result.triangles[2] > 1200)
                throw new InvalidOperationException("House exceeded geometry budget: " + string.Join(",",result.triangles) + "; solids=" + result.solids.Length);
            foreach (var route in result.stairs)
                if (route.clearWidth < 1.55f || route.slopeDegrees > 32f || route.maximumVisualRiser > .17f)
                    throw new InvalidOperationException("House stair clearance/slope/riser validation failed.");
            if (result.bounds.size.x <= 0 || result.bounds.size.y <= 0 || result.bounds.size.z <= 0)
                throw new InvalidOperationException("Invalid house bounds.");
        }
        public static void Destroy(Result result)
        {
            if (result == null) return;
            foreach (var mesh in result.levels) if (mesh != null && !UnityEditor.AssetDatabase.Contains(mesh)) UnityEngine.Object.DestroyImmediate(mesh);
            if (result.collision != null && !UnityEditor.AssetDatabase.Contains(result.collision)) UnityEngine.Object.DestroyImmediate(result.collision);
        }
    }
}
#endif
