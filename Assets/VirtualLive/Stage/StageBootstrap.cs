using System.Collections;
using System.IO;
using System.Threading.Tasks;
using UniVRM10;
using UnityEngine;

namespace VirtualLive.Stage
{
    public enum StageStatus
    {
        NotBuilt,
        Building,
        Ready,
        MissingAvatars,
        Failed,
    }

    // 무대를 코드로 만든다. 장면에는 이 컴포넌트 하나만 둔다.
    // 다시 Build하면 이전 무대를 지우고 StageLayout 값으로 같은 무대를 다시 만든다.
    // 아바타 파일이 없으면 받는 명령을 경고로 알리고 예외 없이 멈춘다(MissingAvatars).
    [DefaultExecutionOrder(-1000)]
    public sealed class StageBootstrap : MonoBehaviour
    {
        [Tooltip("비우면 Assets/Avatars/Downloaded")]
        [SerializeField] string avatarDirectory = "";
        [SerializeField] bool buildOnStart = true;

        int _generation;

        public StageStatus Status { get; private set; } = StageStatus.NotBuilt;
        public StageRig Rig { get; private set; }
        public StageCameraDirector Director => Rig?.Director;

        public string AvatarDirectory
        {
            get => string.IsNullOrEmpty(avatarDirectory)
                ? Path.Combine(Application.dataPath, StageLayout.DefaultAvatarDirectory)
                : avatarDirectory;
            set => avatarDirectory = value;
        }

        public bool BuildOnStart
        {
            get => buildOnStart;
            set => buildOnStart = value;
        }

        IEnumerator Start()
        {
            if (buildOnStart) yield return Build();
        }

        public IEnumerator Build()
        {
            Clear();
            var generation = ++_generation;
            Status = StageStatus.Building;

            var missing = MissingAvatarFiles();
            if (missing != null)
            {
                Debug.LogWarning($"[Stage] avatar files missing in {AvatarDirectory}: {missing}. " +
                                 $"Run `{StageLayout.FetchCommand}` from the project root, then press Play again.");
                Status = StageStatus.MissingAvatars;
                yield break;
            }

            if (!StageBuilder.HasOutlineFeature())
                Debug.LogWarning("[Stage] MToonOutlineRenderFeature is not on the URP renderer; outlines will not draw. " +
                                 "Run menu VirtualLive/Stage/Add MToon Outline Feature.");

            Rig = StageBuilder.BuildEnvironment(transform);
            var avatarRoot = Rig.Root.transform.Find("Avatars");

            foreach (var spec in StageLayout.Avatars)
            {
                var path = Path.Combine(AvatarDirectory, spec.FileName);
                Task<Vrm10Instance> load = Vrm10.LoadPathAsync(path, canLoadVrm0X: true);
                while (!load.IsCompleted) yield return null;
                if (generation != _generation)
                {
                    // 불러오는 사이에 Clear나 다른 Build가 이 무대를 버렸다.
                    if (load.Status == TaskStatus.RanToCompletion && load.Result != null) Destroy(load.Result.gameObject);
                    yield break;
                }
                if (load.IsFaulted || load.IsCanceled || load.Result == null)
                {
                    Debug.LogError($"[Stage] failed to load {spec.FileName}: {load.Exception?.GetBaseException().Message}");
                    Status = StageStatus.Failed;
                    yield break;
                }
                var instance = load.Result;
                instance.name = spec.Name;
                var t = instance.transform;
                t.SetParent(avatarRoot, false);
                t.localPosition = new Vector3(spec.X, 0f, 0f);
                t.localRotation = Quaternion.identity;
                t.localScale = Vector3.one * spec.UniformScale;

                var avatar = new StageAvatar { Spec = spec, Instance = instance };
                StageBuilder.ApplyAvatarLook(avatar);
                Rig.Avatars.Add(avatar);
            }

            Status = StageStatus.Ready;
            Debug.Log($"[Stage] ready: {Rig.Avatars.Count} avatars, {Rig.Lights.Count} lights, " +
                      $"{Rig.Director.Shots.Count} shots, live {Rig.Director.CurrentShot}");
        }

        public void Clear()
        {
            _generation++;
            if (Rig?.Root != null) Destroy(Rig.Root);
            Rig = null;
            Status = StageStatus.NotBuilt;
        }

        string MissingAvatarFiles()
        {
            string missing = null;
            foreach (var spec in StageLayout.Avatars)
            {
                if (File.Exists(Path.Combine(AvatarDirectory, spec.FileName))) continue;
                missing = missing == null ? spec.FileName : missing + ", " + spec.FileName;
            }
            return missing;
        }

        void OnDestroy() => Clear();
    }
}
