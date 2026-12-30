using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Lab.Neural
{
    /// <summary>Offline only. Keep batches bounded and synchronize for every output block.</summary>
    public static class VolumeReference
    {
        internal const string Root = NeuralMaterialCheck.Root;
        internal const string Cache = Root + "/Offline~/results/L2/cache/";

        [MenuItem("Tools/Neural Material/Trace L2 reference")]
        public static void Trace()
        {
            var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(Root + "/Editor/VolumeReference.compute");
            if (!shader || !SystemInfo.supportsComputeShaders) throw new NotSupportedException("Compute required");
            int kernel = shader.FindKernel("TraceVolume");
            Run(shader, kernel, "train", "train", 512, 104729);
            Run(shader, kernel, "test", "testA", 8192, 479909);
            Run(shader, kernel, "test", "testB", 8192, 971209);
            File.WriteAllText(Cache+"device.txt",
                $"{Application.unityVersion} / {SystemInfo.graphicsDeviceType} / {SystemInfo.graphicsDeviceName}");
        }

        static void Run(ComputeShader shader, int kernel, string set, string output, int samples, int seed)
        {
            byte[] raw = File.ReadAllBytes(Cache + set + ".f32");
            const int stride = 12 * sizeof(float);
            int count = raw.Length / stride;
            if (count == 0 || count*stride != raw.Length) throw new InvalidDataException("Malformed query size");
            int block = Math.Min(4096, 2097152 / samples);
            using var input = new ComputeBuffer(count, stride);
            using var result = new ComputeBuffer(block*2, 16);
            var data = new float[raw.Length/4];
            Buffer.BlockCopy(raw, 0, data, 0, raw.Length);
            input.SetData(data);
            shader.SetBuffer(kernel, "_Queries", input);
            shader.SetBuffer(kernel, "_Trace", result);
            shader.SetInt("_Samples", samples);
            shader.SetInt("_Seed", seed);
            var values = new Vector4[2*block];
            var packed = new float[block*8];
            var bytes = new byte[packed.Length*4];
            using var stream = File.Create(Cache + output + ".trace");
            for (int start=0; start<count; start+=block)
            {
                int n = Math.Min(block, count-start);
                shader.SetInt("_Start", start);
                shader.SetInt("_Count", n);
                shader.Dispatch(kernel, n, 1, 1);
                result.GetData(values, 0, 0, n*2);
                for (int i=0; i<n*2; i++)
                for (int c=0; c<4; c++) packed[4*i+c] = values[i][c];
                Buffer.BlockCopy(packed, 0, bytes, 0, n*32);
                stream.Write(bytes, 0, n*32);
                if (start % (block*100)==0) Debug.Log($"L2 {output} {start}/{count}");
            }
            Debug.Log($"L2 {output} complete: {count} queries at {samples} samples");
        }
    }
}
