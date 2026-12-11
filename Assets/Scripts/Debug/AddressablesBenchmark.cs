using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.Profiling;

/// <summary>
/// Addressables 적용 전후 비교 (실험용, 개발 빌드 전용)
/// -addrbench 결과.csv 인자로 실행하면 두 던전 씬을 번갈아 로드하며 로딩 시간과 메모리를 기록하고 종료한다
/// A: 보스가 씬에 배치된 원본 / B: 보스를 Addressables로 불러오는 실험 씬
/// </summary>
public static class AddressablesBenchmark
{
    private const string AddressableScene = "Dungeon_Addr_Experiment";
    private const int Rounds = 11;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void StartIfRequested()
    {
        if (!UnityEngine.Debug.isDebugBuild) return;

        string[] args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, "-addrbench");
        if (index < 0 || index + 1 >= args.Length) return;

        RunAsync(args[index + 1]).Forget();
    }

    private static async UniTaskVoid RunAsync(string outputPath)
    {
        // 창이 뒤에 있어도 측정이 멈추지 않게 한다
        Application.runInBackground = true;
        if (!ServiceLocator.TryGet(out SceneLoader loader)) return;

        var csv = new StringBuilder("round,variant,load_ms,total_alloc_mb,gfx_mb,mesh_count,mesh_mb,texture_count,texture_mb,duplicated_names\n");
        for (int round = 0; round < Rounds; round++)
        {
            foreach (string scene in new[] { SceneNames.Dungeon, AddressableScene })
            {
                await loader.LoadAsync(SceneNames.Title);
                await Resources.UnloadUnusedAssets();
                GC.Collect();
                await UniTask.DelayFrame(30);

                AddressableSpawner.IsReady = false;
                var watch = Stopwatch.StartNew();
                await loader.LoadAsync(scene);
                if (scene == AddressableScene) await UniTask.WaitUntil(() => AddressableSpawner.IsReady);
                watch.Stop();
                await UniTask.DelayFrame(60);

                csv.Append(Sample(round, scene == AddressableScene ? "B_addressables" : "A_scene", watch.Elapsed.TotalMilliseconds));
                File.WriteAllText(outputPath, csv.ToString());
            }
        }
        Application.Quit();
    }

    private static string Sample(int round, string variant, double loadMs)
    {
        Mesh[] meshes = Resources.FindObjectsOfTypeAll<Mesh>();
        Texture2D[] textures = Resources.FindObjectsOfTypeAll<Texture2D>();

        // 같은 이름의 에셋이 두 벌 올라와 있으면 번들 중복 로드를 의심할 수 있다
        IEnumerable<UnityEngine.Object> assets = meshes.Cast<UnityEngine.Object>().Concat(textures);
        int duplicated = assets.Where(a => a.name.StartsWith("Paladin"))
            .GroupBy(a => a.GetType().Name + "/" + a.name)
            .Count(g => g.Count() > 1);

        return string.Format(CultureInfo.InvariantCulture, "{0},{1},{2:F1},{3:F2},{4:F2},{5},{6:F2},{7},{8:F2},{9}\n",
            round, variant, loadMs,
            Megabytes(Profiler.GetTotalAllocatedMemoryLong()),
            Megabytes(Profiler.GetAllocatedMemoryForGraphicsDriver()),
            meshes.Length, Megabytes(meshes.Sum(m => Profiler.GetRuntimeMemorySizeLong(m))),
            textures.Length, Megabytes(textures.Sum(t => Profiler.GetRuntimeMemorySizeLong(t))),
            duplicated);
    }

    private static double Megabytes(long bytes) => bytes / 1048576.0;
}
