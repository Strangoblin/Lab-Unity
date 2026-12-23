using System.Linq;
using UnityEditor;
using UnityEngine;
using Sampling = Mine.SSVGI.Editor.SurfacePointBaker.Sampling;

namespace Mine.SSVGI.Editor
{
    /// <summary>Unroll the four test strips by arc length for inspection only. No UV data enters the bake.</summary>
    public sealed class TopologyInspector : EditorWindow
    {
        public enum Layer { Mesh, Paths, Distance, Importance, InitialRegions, FinalRegions, Order, Points, Confidence, Residual }
        static readonly Sampling[] Methods = {Sampling.Geodesic,Sampling.Weighted,Sampling.Direct};
        static readonly Layer[] GraphLayers = {Layer.Mesh,Layer.Paths,Layer.Distance,Layer.Importance,Layer.InitialRegions,Layer.FinalRegions,Layer.Order,Layer.Points};
        static readonly Layer[] DirectLayers = {Layer.Mesh,Layer.Points,Layer.Order,Layer.Importance,Layer.Confidence,Layer.Residual,Layer.Distance,Layer.FinalRegions};
        int _shape = 1;
        Layer _layer = Layer.Points;
        int _method = 2;
        SurfacePointBaker.Analysis _trace;
        Vector3[] _points;
        Texture2D _map;

        [MenuItem("Tools/SSVGI/Topology Inspector")]
        static void Open() => GetWindow<TopologyInspector>("GI · Topology");

        void OnDisable() => ReleaseMap();

        void ReleaseMap()
        {
            if (_map) DestroyImmediate(_map);
        }

        void OnGUI()
        {
            EditorGUI.BeginChangeCheck();
            _shape = EditorGUILayout.Popup("Source", _shape, TopologyLab.Names);
            _method = EditorGUILayout.Popup("Sampling",_method,new[] {"Geodesic","Weighted","Direct"});
            bool bake = EditorGUI.EndChangeCheck() || _trace == null;
            bool direct = Methods[_method] == Sampling.Direct;
            var layers = direct ? DirectLayers : GraphLayers;
            if (!layers.Contains(_layer)) _layer = Layer.Points;
            EditorGUI.BeginChangeCheck();
            _layer = layers[EditorGUILayout.Popup("Layer",System.Array.IndexOf(layers,_layer),
                layers.Select(l=>ObjectNames.NicifyVariableName(l.ToString())).ToArray())];
            if (EditorGUI.EndChangeCheck() || bake || !_map)
            {
                ReleaseMap();
                if (bake)
                {
                    var layout = TopologyLab.Generate(_shape,Methods[_method],out _trace);
                    _points = layout.positions;
                    DestroyImmediate(layout.mesh);
                    DestroyImmediate(layout);
                }
                _map = Plot(_shape,_layer,_trace,_points);
            }
            EditorGUILayout.HelpBox(direct
                ? "横轴为截面弧长。Order 按生成顺序从青到橙。Confidence 越亮两组射线越一致，Residual 越红表示 SH9 插值误差越大。仅分析物体空间。"
                : "横轴为截面弧长，纵轴为高度。A 青、B 橙、C 白。距离和密度从暗到亮，Order 从青到橙。仅分析原型数据，不改变当前场景。",MessageType.Info);
            var rect = GUILayoutUtility.GetRect(20,20,GUILayout.ExpandWidth(true),GUILayout.ExpandHeight(true));
            GUI.DrawTexture(rect,_map,ScaleMode.ScaleToFit);
        }

        // A fixed metric scale makes density comparable. Nearest-node fill is used for debug fields only.
        public static Texture2D Plot(int shape, Layer layer, SurfacePointBaker.Analysis trace, Vector3[] points)
        {
            const int scale = 192, pad = 14, h = 2*scale+2*pad+1;
            var profile = TopologyLab.Profile(shape);
            var arc = new float[profile.Length];
            for (int i = 1; i < arc.Length; i++) arc[i] = arc[i-1] + (profile[i] - profile[i-1]).magnitude;
            int w = Mathf.RoundToInt(arc.Last()*scale) + 2*pad+1;
            var ink = new Color(.043f,.075f,.12f);
            var mint = new Color(.2f,.95f,.85f);
            var orange = new Color(1,.54f,.17f);
            var colors = new[] {mint,orange,Color.white};
            var pixels = Enumerable.Repeat((Color32)ink,w*h).ToArray();
            var nearest = Enumerable.Repeat(float.PositiveInfinity,w*h).ToArray();
            Vector2 Map(Vector3 p)
            {
                var q = new Vector2(p.x,p.z);
                float best = float.MaxValue, s = 0;
                for (int i = 1; i < profile.Length; i++)
                {
                    var edge = profile[i] - profile[i-1];
                    float t = Mathf.Clamp01(Vector2.Dot(q-profile[i-1],edge)/edge.sqrMagnitude);
                    float d = (profile[i-1]+t*edge-q).sqrMagnitude;
                    if (d < best) { best = d; s = Mathf.Lerp(arc[i-1],arc[i],t); }
                }
                return new Vector2(pad+s*scale,pad+p.y*scale);
            }
            void Dot(Vector2 p, int radius, Color c, bool field = false)
            {
                int x0 = Mathf.RoundToInt(p.x), y0 = Mathf.RoundToInt(p.y);
                for (int y = y0-radius; y <= y0+radius; y++)
                for (int x = x0-radius; x <= x0+radius; x++)
                {
                    float d = (x-p.x)*(x-p.x)+(y-p.y)*(y-p.y);
                    if (d > radius*radius || x < 0 || x >= w || y < 0 || y >= h) continue;
                    int index = y*w+x;
                    if (field)
                    {
                        if (x<pad || y<pad || x>=w-pad || y>=h-pad || nearest[index] <= d) continue;
                        nearest[index] = d;
                    }
                    pixels[index] = c;
                }
            }
            void Line(int a, int b, int radius, Color c)
            {
                var p = Map(trace.original[a]);
                var q = Map(trace.original[b]);
                int n = Mathf.Max(1,Mathf.CeilToInt(Vector2.Distance(p,q)));
                for (int j=0; j<=n; j++) Dot(Vector2.Lerp(p,q,j/(float)n),radius,c);
            }
            if (layer == Layer.Mesh || layer == Layer.Paths)
            {
                for (int i=0; i<trace.triangles.Length; i++)
                    Line(trace.triangles[i],trace.triangles[i%3 == 2 ? i-2 : i+1],1,new Color(.19f,.3f,.42f));
                foreach (var p in trace.original) Dot(Map(p),3,new Color(.53f,.65f,.72f));
                if (layer == Layer.Paths)
                {
                    var paths = new[] {trace.ab,trace.bc,trace.ca};
                    for (int i=0; i<3; i++)
                    {
                        var path = paths[i];
                        for (int j=1; j<path.Length; j++) Line(path[j-1],path[j],2,colors[i]);
                    }
                }
            }
            else if (layer != Layer.Points && layer != Layer.Order)
            {
                float max = trace.distance.Max();
                for (int i=0; i<trace.nodes.Length; i++)
                {
                    Color c = layer switch {
                        Layer.Distance => Color.Lerp(ink,mint,trace.distance[i]/Mathf.Max(max,1e-6f)),
                        Layer.Confidence => Color.Lerp(ink,mint,trace.confidence[i]),
                        Layer.Residual => Color.Lerp(ink,new Color(1,.25f,.18f),trace.residual[i]/.35f),
                        Layer.Importance => Color.Lerp(new Color(.09f,.23f,.34f),orange,(trace.importance[i]-1)/.75f),
                        Layer.InitialRegions => colors[trace.region[i]]*.58f,
                        _ => Color.HSVToRGB((trace.owner[i]*.618034f)%1,.62f,.57f)
                    };
                    Dot(Map(trace.nodes[i]),trace.confidence==null ? 16 : 36,c,true);
                }
            }
            if (trace.landmarks != null && (layer == Layer.Paths || layer == Layer.InitialRegions || layer == Layer.Distance))
                for (int i=0; i<3; i++)
                {
                    var p = Map(trace.original[trace.landmarks[i]]);
                    Dot(p,10,ink);
                    Dot(p,7,colors[i]);
                }
            if (layer == Layer.Order || layer == Layer.FinalRegions || layer == Layer.Points)
                for (int i=0; i<points.Length; i++)
                {
                    bool order = layer == Layer.Order;
                    var p = Map(order && trace.seeds!=null ? trace.nodes[trace.seeds[i]] : points[i]);
                    Dot(p,6,ink);
                    Dot(p,4,order ? Color.Lerp(mint,orange,i/(float)points.Length) : Color.white);
                }
            var texture = new Texture2D(w,h,TextureFormat.RGBA32,false);
            texture.SetPixels32(pixels);
            texture.Apply();
            return texture;
        }
    }
}
