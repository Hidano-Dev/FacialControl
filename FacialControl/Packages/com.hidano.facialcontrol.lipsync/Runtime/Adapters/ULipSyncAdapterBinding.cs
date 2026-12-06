using System;
using System.Collections.Generic;
using System.Reflection;
using Hidano.FacialControl.Adapters.InputSources;
using Hidano.FacialControl.Adapters.Playable;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.LipSync.Adapters.Devices;
using Hidano.FacialControl.LipSync.Adapters.PhonemeEntries;
using UnityEngine;

namespace Hidano.FacialControl.LipSync.Adapters
{
    [Serializable]
    [FacialAdapterBinding(displayName: "uLipSync")]
    public sealed class ULipSyncAdapterBinding
        : AdapterBindingBase,
            IAdapterBindingInitialDefaults,
            IAdapterBindingTargetLayerInputs
    {
        private static readonly string[] DefaultPhonemeIds = { "A", "I", "U", "E", "O" };

        /// <summary>既定の slug。音素 A のソースは <c>lipsync:a</c> になる。</summary>
        public const string DefaultSlug = "lipsync";

        /// <summary>音素ソースを足す既定のレイヤー名。</summary>
        public const string DefaultTargetLayer = "lipsync";

        /// <summary>slot 方式（HID-533 以前）からの移行ガイド。</summary>
        public const string MigrationGuidePath =
            "Packages/com.hidano.facialcontrol.lipsync/Documentation~/migration-slots-to-expressions.md";
        private const string DefaultProfileResourcePath =
            "FacialControl/LipSync/Default uLipSync Profile";

        [SerializeField]
        private uLipSync.Profile _analyzerProfile;

        [SerializeReference]
        private List<PhonemeEntryBase> _phonemeEntries = new List<PhonemeEntryBase>();

        // 音素ソース（<slug>:<音素 id の小文字>）を起動時に自動で足すレイヤー（HID-533）。空なら先頭レイヤー。
        [SerializeField]
        private string _targetLayer = DefaultTargetLayer;

        [SerializeField]
        private float _maxWeightScale = 1f;

        // 発話ゲート設定の版。0 はフィールド追加前のアセット（[SerializeReference] の復元でフィールド初期化子に
        // 頼らず、0 なら既定値を入れ直す）。
        private const int CurrentVoiceGateSettingsVersion = 1;

        [SerializeField]
        private int _voiceGateSettingsVersion = CurrentVoiceGateSettingsVersion;

        [SerializeField]
        private bool _voiceGateEnabled = true;

        [SerializeField]
        private float _voiceOnThreshold = ULipSyncVoiceGate.DefaultOnThreshold;

        [SerializeField]
        private float _voiceOffThreshold = ULipSyncVoiceGate.DefaultOffThreshold;

        [SerializeField]
        private float _voiceHoldTime = ULipSyncVoiceGate.DefaultHoldTime;

        [SerializeField]
        private float _voiceAttackTime = ULipSyncVoiceGate.DefaultAttackTime;

        [SerializeField]
        private float _voiceReleaseTime = ULipSyncVoiceGate.DefaultReleaseTime;

        [SerializeField]
        private float _voiceStaleTimeout = ULipSyncVoiceGate.DefaultStaleTimeout;

        [SerializeField]
        private List<string> _suppressBlendShapeNames = new List<string>();

        [NonSerialized]
        private ULipSyncVoiceGate _voiceGate;

        [NonSerialized]
        private string[] _gateLayerNames;

        [NonSerialized]
        private FacialController _facialController;

        [NonSerialized]
        private bool _gateActive;

        [NonSerialized]
        private bool _analyzerUpdated;

        [NonSerialized]
        private DeviceDescriptor _runtimeDescriptor;

        [NonSerialized]
        private bool _hasConfiguredDescriptor;

        [NonSerialized]
        private IAsioDriverEnumerator _asioEnumerator;

        [NonSerialized]
        private IMicrophoneDeviceEnumerator _microphoneEnumerator;

        [NonSerialized]
        private AudioSource _audioSource;

        [NonSerialized]
        private uLipSync.uLipSync _analyzer;

        [NonSerialized]
        private uLipSync.uLipSyncMicrophone _microphoneInput;

        [NonSerialized]
        private uLipSync.uLipSyncAsioInput _asioInput;

        [NonSerialized]
        private ULipSyncEventBridge _eventBridge;

        [NonSerialized]
        private FacialControlULipSyncBlendShape _blendShape;

        [NonSerialized]
        private ULipSyncProvider _provider;

        [NonSerialized]
        private List<string> _registeredPhonemeSubIds;

        [NonSerialized]
        private List<TargetLayerInput> _registeredTargetLayerInputs;

        [NonSerialized]
        private Dictionary<string, string> _defaultExpressionIds;

        [NonSerialized]
        private GameObject _hostGameObject;

        [NonSerialized]
        private bool _started;

        [NonSerialized]
        private IInputSourceRegistry _inputSourceRegistry;

        [NonSerialized]
        private AdapterSlug _registeredSlug;

        [NonSerialized]
        private bool _swapPending;

        [NonSerialized]
        private DeviceDescriptor _pendingDescriptor;

        [NonSerialized]
        private bool _addedAudioSource;

        [NonSerialized]
        private HashSet<string> _loggedWarnings;

        public ULipSyncAdapterBinding()
        {
            Slug = DefaultSlug;
        }

        /// <summary>発話ゲートを使うか。OFF なら入力源は常に有効（従来挙動）。</summary>
        public bool VoiceGateEnabled
        {
            get { EnsureVoiceGateSettings(); return _voiceGateEnabled; }
            set { EnsureVoiceGateSettings(); _voiceGateEnabled = value; }
        }

        /// <summary>発話開始のしきい値（activity）。</summary>
        public float VoiceOnThreshold
        {
            get { EnsureVoiceGateSettings(); return _voiceOnThreshold; }
            set { EnsureVoiceGateSettings(); _voiceOnThreshold = value; }
        }

        /// <summary>発話継続のしきい値（activity）。On より大きい値は On と同じ扱い。</summary>
        public float VoiceOffThreshold
        {
            get { EnsureVoiceGateSettings(); return _voiceOffThreshold; }
            set { EnsureVoiceGateSettings(); _voiceOffThreshold = value; }
        }

        /// <summary>Off を下回ってから発話終了とみなすまでの秒数。</summary>
        public float VoiceHoldTime
        {
            get { EnsureVoiceGateSettings(); return _voiceHoldTime; }
            set { EnsureVoiceGateSettings(); _voiceHoldTime = value; }
        }

        /// <summary>gate weight が 0 → 1 に上がる秒数。</summary>
        public float VoiceAttackTime
        {
            get { EnsureVoiceGateSettings(); return _voiceAttackTime; }
            set { EnsureVoiceGateSettings(); _voiceAttackTime = value; }
        }

        /// <summary>gate weight が 1 → 0 に下がる秒数。</summary>
        public float VoiceReleaseTime
        {
            get { EnsureVoiceGateSettings(); return _voiceReleaseTime; }
            set { EnsureVoiceGateSettings(); _voiceReleaseTime = value; }
        }

        /// <summary>uLipSync のコールバックが途絶えてから activity = 0 とみなす秒数（0 以下で無効）。</summary>
        public float VoiceStaleTimeout
        {
            get { EnsureVoiceGateSettings(); return _voiceStaleTimeout; }
            set { EnsureVoiceGateSettings(); _voiceStaleTimeout = value; }
        }

        /// <summary>発話中に 0 で押さえ込む BlendShape 名。変更は次回の起動から反映する。</summary>
        public List<string> SuppressBlendShapeNames
        {
            get => _suppressBlendShapeNames ??= new List<string>();
            set => _suppressBlendShapeNames = value ?? new List<string>();
        }

        /// <summary>発話ゲートの状態（activity / Speaking / weight）。起動前は null。</summary>
        public ULipSyncVoiceGate VoiceGate => _voiceGate;

        /// <summary>発話ゲートがレイヤー weight を書くレイヤー名。起動前は空。</summary>
        public IReadOnlyList<string> GateLayerNames => _gateLayerNames ?? Array.Empty<string>();

        /// <summary>
        /// 発話ゲート設定が版 0（フィールド追加前のアセット）なら既定値を入れる。
        /// </summary>
        public void EnsureVoiceGateSettings()
        {
            if (_voiceGateSettingsVersion >= CurrentVoiceGateSettingsVersion)
            {
                return;
            }

            _voiceGateEnabled = true;
            _voiceOnThreshold = ULipSyncVoiceGate.DefaultOnThreshold;
            _voiceOffThreshold = ULipSyncVoiceGate.DefaultOffThreshold;
            _voiceHoldTime = ULipSyncVoiceGate.DefaultHoldTime;
            _voiceAttackTime = ULipSyncVoiceGate.DefaultAttackTime;
            _voiceReleaseTime = ULipSyncVoiceGate.DefaultReleaseTime;
            _voiceStaleTimeout = ULipSyncVoiceGate.DefaultStaleTimeout;
            _suppressBlendShapeNames ??= new List<string>();
            _voiceGateSettingsVersion = CurrentVoiceGateSettingsVersion;
        }

        /// <summary>
        /// 音素ソースを起動時に自動で足すレイヤー名。空なら先頭レイヤー。変更は次回の起動から反映する。
        /// </summary>
        public string TargetLayer
        {
            get => _targetLayer ?? string.Empty;
            set => _targetLayer = value ?? string.Empty;
        }

        /// <inheritdoc />
        /// <remarks>
        /// 音素エントリごとに <c>&lt;slug&gt;:&lt;音素 id の小文字&gt;</c> を <see cref="TargetLayer"/> へ足す。
        /// <paramref name="configured"/> が false なら、起動時に実際に登録した音素だけを返す。
        /// </remarks>
        public IReadOnlyList<TargetLayerInput> GetTargetLayerInputs(bool configured)
        {
            if (!configured)
            {
                return _registeredTargetLayerInputs != null
                    ? _registeredTargetLayerInputs.ToArray()
                    : Array.Empty<TargetLayerInput>();
            }

            var result = new List<TargetLayerInput>();
            if (_phonemeEntries == null)
            {
                return result;
            }

            string slug = string.IsNullOrEmpty(Slug) ? DefaultSlug : Slug;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < _phonemeEntries.Count; i++)
            {
                string phonemeId = _phonemeEntries[i]?.PhonemeId;
                if (string.IsNullOrEmpty(phonemeId))
                {
                    continue;
                }

                string id = LipSyncPhonemeOverlayInputSource.ComposeId(slug, phonemeId);
                if (seen.Add(id) && InputSourceId.TryParse(id, out _))
                {
                    result.Add(new TargetLayerInput(TargetLayer, id));
                }
            }

            return result;
        }
        /// <summary>
        /// Inspector で binding を新規追加した直後に呼ばれ、
        /// AIUEO 5 音素分の <see cref="ExpressionPhonemeEntry"/> をプリセットする。
        /// ExpressionId は未割り当てのまま追加され、ユーザーが Inspector で割り当てる。
        /// </summary>
        public void ApplyInitialDefaults()
        {
            EnsureVoiceGateSettings();

            if (_phonemeEntries == null)
            {
                _phonemeEntries = new List<PhonemeEntryBase>(DefaultPhonemeIds.Length);
            }

            if (_phonemeEntries.Count > 0)
            {
                return;
            }

            for (int i = 0; i < DefaultPhonemeIds.Length; i++)
            {
                _phonemeEntries.Add(new ExpressionPhonemeEntry
                {
                    PhonemeId = DefaultPhonemeIds[i],
                    MaxWeight = 100f,
                });
            }
        }

        public uLipSync.uLipSync Analyzer => _analyzer;

        public ULipSyncProvider Provider => _provider;

        public bool IsStarted => _started;

        public void Configure(
            DeviceDescriptor deviceDescriptor,
            uLipSync.Profile analyzerProfile,
            IReadOnlyList<PhonemeEntryBase> phonemeEntries,
            IAsioDriverEnumerator asioEnumerator = null,
            IMicrophoneDeviceEnumerator microphoneEnumerator = null)
        {
            _runtimeDescriptor = deviceDescriptor;
            _hasConfiguredDescriptor = true;
            _analyzerProfile = analyzerProfile;
            _phonemeEntries = phonemeEntries == null
                ? new List<PhonemeEntryBase>()
                : new List<PhonemeEntryBase>(phonemeEntries);
            _asioEnumerator = asioEnumerator;
            _microphoneEnumerator = microphoneEnumerator;
        }

        public void Configure(
            uLipSync.Profile analyzerProfile,
            IReadOnlyList<PhonemeEntryBase> phonemeEntries,
            IAsioDriverEnumerator asioEnumerator = null,
            IMicrophoneDeviceEnumerator microphoneEnumerator = null)
        {
            _analyzerProfile = analyzerProfile;
            _phonemeEntries = phonemeEntries == null
                ? new List<PhonemeEntryBase>()
                : new List<PhonemeEntryBase>(phonemeEntries);
            _asioEnumerator = asioEnumerator;
            _microphoneEnumerator = microphoneEnumerator;
        }

        public override void OnStart(in AdapterBuildContext ctx)
        {
            ClearLoggedWarnings();

            if (_started)
            {
                return;
            }

            EnsureVoiceGateSettings();

            if (ctx.HostGameObject == null)
            {
                Debug.LogError("[ULipSyncAdapterBinding] HostGameObject is null.");
                return;
            }

            if (!_hasConfiguredDescriptor)
            {
                _runtimeDescriptor = LipSyncDeviceStore.Load();
            }

            if (_phonemeEntries == null || _phonemeEntries.Count == 0)
            {
                Debug.LogWarning(
                    $"[ULipSyncAdapterBinding] No phoneme entries are configured. Slug='{Slug}'");
                return;
            }

            if (!AdapterSlug.TryParse(Slug, out var slug))
            {
                Debug.LogError(
                    $"[ULipSyncAdapterBinding] Slug '{Slug ?? "<null>"}' is not a valid AdapterSlug.");
                return;
            }

            if (HasRegistrationConflict(ctx, slug))
            {
                return;
            }

            DeviceResolution resolution = ResolveDevice(_runtimeDescriptor);
            if (resolution.Kind == DeviceKind.Unresolved)
            {
                LogUnresolvedDevice(_runtimeDescriptor, resolution);
                return;
            }

            if (string.IsNullOrWhiteSpace(_runtimeDescriptor.DeviceName))
            {
                Debug.Log(
                    $"[ULipSyncAdapterBinding] リップシンクデバイスが未選択のため、既定のマイク '{resolution.DeviceNameMatched}' を使用します。"
                    + " 別のデバイスを使う場合は binding Inspector で選択してください。");
            }

            uLipSync.Profile profile = ResolveAnalyzerProfile();
            if (profile == null)
            {
                Debug.LogError(
                    "[ULipSyncAdapterBinding] Analyzer profile is not configured and the default profile " +
                    "could not be loaded.");
                return;
            }

            PhonemeSnapshot[] snapshots = BuildSnapshots(ctx);
            try
            {
                _hostGameObject = ctx.HostGameObject;
                _audioSource = _hostGameObject.GetComponent<AudioSource>();
                if (_audioSource == null)
                {
                    _audioSource = _hostGameObject.AddComponent<AudioSource>();
                    _addedAudioSource = true;
                }

                _analyzer = _hostGameObject.AddComponent<uLipSync.uLipSync>();
                _analyzer.profile = profile;

                AddInputComponent(_hostGameObject, resolution);

                // uLipSync 公式の音量正規化・SmoothDamp・sum=1 正規化を委譲する算出器。
                // min/max/smoothness/usePhonemeBlend は uLipSync 既定値のまま据え置き、
                // FacialControl 側では一切加工しない。External モードのため SkinnedMeshRenderer 不要。
                _blendShape = _hostGameObject.AddComponent<FacialControlULipSyncBlendShape>();
                _blendShape.ConfigurePhonemes(BuildPhonemeIdList(snapshots));
                _analyzer.onLipSyncUpdate.AddListener(_blendShape.OnLipSyncUpdate);
                _analyzer.onLipSyncUpdate.AddListener(OnAnalyzerLipSyncUpdate);

                _provider = new ULipSyncProvider(
                    _blendShape,
                    snapshots,
                    ctx.BlendShapeNames.Count);
                _provider.SetSuppressIndices(ResolveSuppressIndices(ctx.BlendShapeNames));
                _inputSourceRegistry = ctx.InputSourceRegistry;
                _registeredSlug = slug;
                RegisterPhonemeInputSources(ctx, slug, snapshots);

                InitializeVoiceGate(ctx);

                _provider.RequestZeroOutputForNextFrame();
                _started = true;
            }
            catch (Exception exception)
            {
                Debug.LogError($"[ULipSyncAdapterBinding] OnStart failed: {exception}");
                RollbackStartedResources();
            }
        }

        /// <inheritdoc />
        /// <remarks>
        /// 発話ゲートを 1 フレーム進め、gate weight を対象レイヤーの weight に書く。
        /// weight が 0 の間は入力源の出力を止めて下位レイヤーをそのまま通す。ヒープ確保なし。
        /// </remarks>
        public override void OnLateTick(float deltaTime)
        {
            if (!_started || _provider == null || _voiceGate == null)
            {
                return;
            }

            if (!_voiceGateEnabled)
            {
                if (_gateActive)
                {
                    // 実行中に OFF にした場合はレイヤー weight を一度 1 に戻す。
                    WriteGateLayerWeights(1f);
                    _gateActive = false;
                }

                _analyzerUpdated = false;
                _provider.OutputEnabled = true;
                _provider.SuppressActive = true;
                return;
            }

            if (!_gateActive)
            {
                _voiceGate.Reset();
                _gateActive = true;
            }

            ApplyVoiceGateSettings();
            float activity = _blendShape != null ? _blendShape.CurrentVolume : 0f;
            float weight = _voiceGate.Tick(deltaTime, activity, _analyzerUpdated);
            _analyzerUpdated = false;

            WriteGateLayerWeights(weight);
            bool open = weight > 0f;
            _provider.OutputEnabled = open;
            _provider.SuppressActive = open;
        }

        public override void OnFixedTick(float fixedDeltaTime)
        {
            if (!_started || !_swapPending)
            {
                return;
            }

            _swapPending = false;

            DeviceDescriptor descriptor = _pendingDescriptor;
            DestroyInputComponents();

            DeviceResolution resolution = ResolveDevice(descriptor);
            if (resolution.Kind == DeviceKind.Unresolved)
            {
                LogUnresolvedDevice(descriptor, resolution);
                return;
            }

            try
            {
                AddInputComponent(_hostGameObject, resolution);
            }
            catch (Exception exception)
            {
                Debug.LogError($"[ULipSyncAdapterBinding] SwapDevice failed: {exception}");
                DestroyInputComponents();
            }
        }

        public void SwapDevice(string deviceName, int disambiguatorIndex)
        {
            if (!_started || _provider == null)
            {
                Debug.LogError("[ULipSyncAdapterBinding] SwapDevice requires a started binding.");
                return;
            }

            _provider.RequestZeroOutputForNextFrame();
            _pendingDescriptor = new DeviceDescriptor
            {
                DeviceName = deviceName,
                DisambiguatorIndex = disambiguatorIndex,
            };
            _swapPending = true;
        }

        public override void Dispose()
        {
            RollbackStartedResources();
        }

        private void OnAnalyzerLipSyncUpdate(uLipSync.LipSyncInfo info)
        {
            _analyzerUpdated = true;
        }

        private void InitializeVoiceGate(in AdapterBuildContext ctx)
        {
            _voiceGate = new ULipSyncVoiceGate();
            ApplyVoiceGateSettings();
            _gateLayerNames = ULipSyncLayerSetup.FindGateLayerNames(
                ULipSyncLayerSetup.AddTargetLayerInputs(
                    ULipSyncLayerSetup.FromProfile(ctx.Profile),
                    ctx.AdapterBindings),
                Slug);
            _facialController = ctx.HostGameObject.GetComponent<FacialController>();
            _gateActive = false;
            _analyzerUpdated = false;

            if (!_voiceGateEnabled)
            {
                return;
            }

            // ゲートが開くまで入力源を止め、下位レイヤーをそのまま通す。
            _provider.OutputEnabled = false;
            _provider.SuppressActive = false;

            if (_gateLayerNames.Length == 0)
            {
                Debug.LogWarning(
                    $"[ULipSyncAdapterBinding] uLipSync のソース（{Slug}:<音素>）だけを "
                    + "ソースに選んだレイヤーがありません（他のソースと同居するレイヤーの weight は書きません）。"
                    + $"発話ゲートはソースの有効 / 無効だけで制御します。Slug='{Slug}'");
            }
        }

        private void ApplyVoiceGateSettings()
        {
            _voiceGate.OnThreshold = _voiceOnThreshold;
            _voiceGate.OffThreshold = _voiceOffThreshold;
            _voiceGate.HoldTime = _voiceHoldTime;
            _voiceGate.AttackTime = _voiceAttackTime;
            _voiceGate.ReleaseTime = _voiceReleaseTime;
            _voiceGate.StaleTimeout = _voiceStaleTimeout;
        }

        private void WriteGateLayerWeights(float weight)
        {
            if (_facialController == null || _gateLayerNames == null)
            {
                return;
            }

            for (int i = 0; i < _gateLayerNames.Length; i++)
            {
                _facialController.SetLayerWeight(_gateLayerNames[i], weight);
            }
        }

        private List<int> ResolveSuppressIndices(IReadOnlyList<string> blendShapeNames)
        {
            var indices = new List<int>();
            if (_suppressBlendShapeNames == null || _suppressBlendShapeNames.Count == 0)
            {
                return indices;
            }

            Dictionary<string, int> nameToIndex = BuildNameToIndex(blendShapeNames);
            List<string> missing = null;
            for (int i = 0; i < _suppressBlendShapeNames.Count; i++)
            {
                string name = _suppressBlendShapeNames[i];
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                if (nameToIndex.TryGetValue(name, out int index))
                {
                    if (!indices.Contains(index))
                    {
                        indices.Add(index);
                    }
                }
                else
                {
                    (missing ??= new List<string>()).Add(name);
                }
            }

            if (missing != null)
            {
                Debug.LogWarning(
                    $"[ULipSyncAdapterBinding] Suppress Blend Shape Names のうちメッシュに無い BlendShape があります: "
                    + $"{string.Join(", ", missing)}. Slug='{Slug}'");
            }

            return indices;
        }

        private DeviceResolution ResolveDevice(DeviceDescriptor descriptor)
        {
            return DeviceResolver.Resolve(
                descriptor,
                _asioEnumerator ?? new DefaultAsioDriverEnumerator(),
                _microphoneEnumerator ?? new DefaultMicrophoneDeviceEnumerator());
        }

        private static void LogUnresolvedDevice(DeviceDescriptor descriptor, DeviceResolution resolution)
        {
            Debug.LogError(
                $"[ULipSyncAdapterBinding] Device '{descriptor.DeviceName}' could not be resolved. " +
                $"DisambiguatorIndex={descriptor.DisambiguatorIndex}, " +
                $"ASIO=[{string.Join(", ", resolution.AvailableAsio)}], " +
                $"Microphone=[{string.Join(", ", resolution.AvailableMic)}]");
        }

        private uLipSync.Profile ResolveAnalyzerProfile()
        {
            if (_analyzerProfile != null)
            {
                return _analyzerProfile;
            }

            return Resources.Load<uLipSync.Profile>(DefaultProfileResourcePath);
        }

        private void AddInputComponent(GameObject hostGameObject, DeviceResolution resolution)
        {
            if (resolution.Kind == DeviceKind.Microphone)
            {
                _microphoneInput = hostGameObject.AddComponent<uLipSync.uLipSyncMicrophone>();
                _microphoneInput.index = resolution.ResolvedIndex;
                _microphoneInput.UpdateMicInfo();
                // UpdateMicInfo は Microphone.devices の状態に応じて index を再設定する経路があり、
                // batchmode / 未接続環境では解決済み index が 0 に巻き戻ることがある。
                // DeviceResolver の解決結果を最終 source-of-truth として再度上書きする。
                _microphoneInput.index = resolution.ResolvedIndex;
                return;
            }

            if (resolution.Kind == DeviceKind.Asio)
            {
                _asioInput = hostGameObject.AddComponent<uLipSync.uLipSyncAsioInput>();
                SetAsioField("lipSync", _analyzer);
                SetAsioField("selectedDeviceIndex", resolution.ResolvedIndex);
            }
        }

        private void DestroyInputComponents()
        {
            if (_microphoneInput != null)
            {
                UnityEngine.Object.Destroy(_microphoneInput);
                _microphoneInput = null;
            }

            if (_asioInput != null)
            {
                _asioInput.StopRecord();
                UnityEngine.Object.Destroy(_asioInput);
                _asioInput = null;
            }
        }

        private void SetAsioField(string fieldName, object value)
        {
            if (_asioInput == null)
            {
                return;
            }

            FieldInfo field = typeof(uLipSync.uLipSyncAsioInput).GetField(
                fieldName,
                BindingFlags.Instance | BindingFlags.NonPublic);
            field?.SetValue(_asioInput, value);
        }

        private static List<string> BuildPhonemeIdList(PhonemeSnapshot[] snapshots)
        {
            var ids = new List<string>(snapshots.Length);
            for (int i = 0; i < snapshots.Length; i++)
            {
                ids.Add(snapshots[i].PhonemeId);
            }

            return ids;
        }

        private PhonemeSnapshot[] BuildSnapshots(in AdapterBuildContext ctx)
        {
            var snapshots = new List<PhonemeSnapshot>(_phonemeEntries.Count);
            Dictionary<string, int> nameToIndex = BuildNameToIndex(ctx.BlendShapeNames);
            _defaultExpressionIds ??= new Dictionary<string, string>(StringComparer.Ordinal);
            _defaultExpressionIds.Clear();

            for (int i = 0; i < _phonemeEntries.Count; i++)
            {
                PhonemeEntryBase entry = _phonemeEntries[i];
                if (entry == null)
                {
                    // BlendShape / AnimationClip 型の音素エントリ（HID-533 で廃止）は型が見つからず null で復元される。
                    Debug.LogWarning(
                        $"[ULipSyncAdapterBinding] Phoneme entry at index {i} is null. Skipping. "
                        + "BlendShape / AnimationClip 型の音素エントリは廃止されました。音素に Expression を割り当てるエントリへ置き換えてください: "
                        + MigrationGuidePath);
                    continue;
                }

                if (string.IsNullOrEmpty(entry.PhonemeId))
                {
                    Debug.LogWarning(
                        $"[ULipSyncAdapterBinding] PhonemeId is empty at index {i}. Skipping.");
                    continue;
                }

                if (!(entry is ExpressionPhonemeEntry expressionEntry)
                    || !TryResolveEntryExpression(expressionEntry, ctx, out Expression expression))
                {
                    continue;
                }

                float[] weights = new float[ctx.BlendShapeNames.Count];
                if (TryFillExpressionSnapshotByExpression(
                        entry.PhonemeId,
                        expression,
                        nameToIndex,
                        entry.MaxWeight,
                        weights))
                {
                    snapshots.Add(new PhonemeSnapshot(entry.PhonemeId, weights));
                    _defaultExpressionIds[entry.PhonemeId] = expression.Id;
                }
            }

            return snapshots.ToArray();
        }
        private bool TryResolveEntryExpression(
            ExpressionPhonemeEntry entry,
            in AdapterBuildContext ctx,
            out Expression expression)
        {
            expression = default;
            string expressionId = entry.ExpressionId;
            if (string.IsNullOrEmpty(expressionId))
            {
                // 割り当てが無い AIUEO は、Id / Name が音素 id と一致する Expression を既定の口形にする。
                if (IsDefaultPhonemeId(entry.PhonemeId)
                    && TryFindExpressionByPhonemeIdHeuristic(ctx, entry.PhonemeId, out expression))
                {
                    return true;
                }

                LogExpressionResolutionWarning(
                    entry.PhonemeId,
                    expressionId,
                    ExpressionWarningCause.EmptyExpressionId);
                return false;
            }

            Expression? found = ctx.Profile.FindExpressionById(expressionId);
            if (!found.HasValue)
            {
                LogExpressionResolutionWarning(
                    entry.PhonemeId,
                    expressionId,
                    ExpressionWarningCause.ExpressionNotFound);
                return false;
            }

            expression = found.Value;
            return true;
        }
        private static bool IsDefaultPhonemeId(string phonemeId)
        {
            for (int i = 0; i < DefaultPhonemeIds.Length; i++)
            {
                if (string.Equals(DefaultPhonemeIds[i], phonemeId, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private bool TryFillExpressionSnapshotByExpression(
            string phonemeId,
            Expression expression,
            IReadOnlyDictionary<string, int> nameToIndex,
            float maxWeight,
            float[] weights)
        {
            ReadOnlySpan<BlendShapeMapping> mappings = expression.BlendShapeValues.Span;
            if (mappings.Length == 0)
            {
                LogExpressionResolutionWarning(
                    phonemeId,
                    expression.Id,
                    ExpressionWarningCause.EmptyBlendShapeValues);
                return false;
            }

            float scale = NormalizeWeight(maxWeight);
            bool anyNonZero = false;
            for (int i = 0; i < mappings.Length; i++)
            {
                int index = FindBlendShapeIndex(nameToIndex, mappings[i].Name);
                if (index < 0)
                {
                    continue;
                }

                float weight = Mathf.Clamp01(mappings[i].Value * scale);
                weights[index] = weight;
                if (weight > 0f)
                {
                    anyNonZero = true;
                }
            }

            return anyNonZero;
        }

        private bool TryFindExpressionByPhonemeIdHeuristic(
            in AdapterBuildContext ctx,
            string phonemeId,
            out Expression expression)
        {
            expression = default;
            if (string.IsNullOrEmpty(phonemeId))
            {
                return false;
            }

            ReadOnlySpan<Expression> expressions = ctx.Profile.Expressions.Span;
            for (int i = 0; i < expressions.Length; i++)
            {
                Expression candidate = expressions[i];
                if (string.Equals(candidate.Id, phonemeId, StringComparison.Ordinal)
                    || string.Equals(candidate.Name, phonemeId, StringComparison.Ordinal))
                {
                    expression = candidate;
                    return true;
                }
            }

            // Japanese display names such as "a" in kana intentionally do not match AIUEO phoneme ids.
            return false;
        }

        private void LogExpressionResolutionWarning(
            string phonemeId,
            string expressionId,
            ExpressionWarningCause cause)
        {
            string normalizedPhonemeId = string.IsNullOrEmpty(phonemeId) ? "<empty>" : phonemeId;
            string normalizedExpressionId = string.IsNullOrEmpty(expressionId) ? "<empty>" : expressionId;
            string key = cause switch
            {
                ExpressionWarningCause.EmptyExpressionId => $"expr-empty:{normalizedPhonemeId}",
                ExpressionWarningCause.ExpressionNotFound =>
                    $"expr-not-found:{normalizedPhonemeId}:{normalizedExpressionId}",
                ExpressionWarningCause.EmptyBlendShapeValues =>
                    $"expr-empty-bs:{normalizedPhonemeId}:{normalizedExpressionId}",
                _ => $"expr-unknown:{normalizedPhonemeId}:{normalizedExpressionId}",
            };

            if (!TryMarkWarningLogged(key))
            {
                return;
            }

            string message = cause switch
            {
                ExpressionWarningCause.EmptyExpressionId =>
                    $"Expression is not assigned (ExpressionId='{normalizedExpressionId}'). "
                    + "Assign an Expression in the Inspector.",
                ExpressionWarningCause.ExpressionNotFound =>
                    $"ExpressionId='{normalizedExpressionId}' does not exist in the profile.",
                ExpressionWarningCause.EmptyBlendShapeValues =>
                    $"ExpressionId='{normalizedExpressionId}' has no BlendShape values.",
                _ => "Expression could not be resolved.",
            };

            Debug.LogWarning(
                $"[ULipSyncAdapterBinding] {message} PhonemeId='{normalizedPhonemeId}'. "
                + "The phoneme entry will be skipped; configure the Expression assignment in the Inspector.");
        }

        private bool TryMarkWarningLogged(string key)
        {
            if (_loggedWarnings == null)
            {
                _loggedWarnings = new HashSet<string>(StringComparer.Ordinal);
            }

            return _loggedWarnings.Add(key);
        }

        private void ClearLoggedWarnings()
        {
            if (_loggedWarnings == null)
            {
                _loggedWarnings = new HashSet<string>(StringComparer.Ordinal);
                return;
            }

            _loggedWarnings.Clear();
        }

        private float NormalizeWeight(float maxWeight)
        {
            return Mathf.Clamp01((maxWeight / 100f) * Mathf.Max(0f, _maxWeightScale));
        }

        private static Dictionary<string, int> BuildNameToIndex(IReadOnlyList<string> blendShapeNames)
        {
            var nameToIndex = new Dictionary<string, int>(blendShapeNames.Count);
            for (int i = 0; i < blendShapeNames.Count; i++)
            {
                string name = blendShapeNames[i];
                if (!string.IsNullOrEmpty(name) && !nameToIndex.ContainsKey(name))
                {
                    nameToIndex.Add(name, i);
                }
            }

            return nameToIndex;
        }

        private static int FindBlendShapeIndex(
            IReadOnlyDictionary<string, int> nameToIndex,
            string blendShapeName)
        {
            if (string.IsNullOrEmpty(blendShapeName))
            {
                return -1;
            }

            return nameToIndex.TryGetValue(blendShapeName, out int index) ? index : -1;
        }

        /// <summary>
        /// 登録しようとする音素ソースがすでに登録済みか（同じ binding の二重初期化）を調べる。
        /// </summary>
        private bool HasRegistrationConflict(in AdapterBuildContext ctx, AdapterSlug slug)
        {
            for (int i = 0; i < _phonemeEntries.Count; i++)
            {
                string phonemeId = _phonemeEntries[i]?.PhonemeId;
                if (string.IsNullOrEmpty(phonemeId))
                {
                    continue;
                }

                string id = LipSyncPhonemeOverlayInputSource.ComposeId(slug.Value, phonemeId);
                if (ctx.InputSourceRegistry.TryResolve(id, out _))
                {
                    Debug.LogError(
                        $"[ULipSyncAdapterBinding] Input source slug '{id}' is already registered. " +
                        "Duplicate binding initialization was skipped.");
                    return true;
                }
            }

            return false;
        }

        private void RegisterPhonemeInputSources(
            in AdapterBuildContext ctx,
            AdapterSlug slug,
            PhonemeSnapshot[] snapshots)
        {
            _registeredPhonemeSubIds ??= new List<string>(snapshots.Length);
            _registeredPhonemeSubIds.Clear();
            _registeredTargetLayerInputs ??= new List<TargetLayerInput>(snapshots.Length);
            _registeredTargetLayerInputs.Clear();

            Dictionary<string, int> nameToIndex = BuildNameToIndex(ctx.BlendShapeNames);
            for (int i = 0; i < snapshots.Length; i++)
            {
                string phonemeId = snapshots[i].PhonemeId;
                string subId = LipSyncPhonemeOverlayInputSource.ToSubId(phonemeId);
                string composed = LipSyncPhonemeOverlayInputSource.ComposeId(slug.Value, phonemeId);
                if (_registeredPhonemeSubIds.Contains(subId))
                {
                    Debug.LogWarning(
                        $"[ULipSyncAdapterBinding] 音素 '{phonemeId}' のソース '{composed}' は別の音素エントリと重複しています"
                        + $"（大文字小文字は区別しません）。先の 1 件だけを使います。Slug='{Slug}'");
                    continue;
                }

                if (!InputSourceId.TryParse(composed, out InputSourceId id))
                {
                    Debug.LogWarning(
                        $"[ULipSyncAdapterBinding] 音素 id '{phonemeId}' はソース id に使えない文字を含むため登録しません"
                        + $"（使える文字は英数字と _ . -）。Slug='{Slug}'");
                    continue;
                }

                if (!_provider.TryGetPhonemeIndex(phonemeId, out _))
                {
                    continue;
                }

                string defaultExpressionId = null;
                _defaultExpressionIds?.TryGetValue(phonemeId, out defaultExpressionId);
                var source = new LipSyncPhonemeOverlayInputSource(
                    id,
                    phonemeId,
                    _provider,
                    ctx.BlendShapeNames.Count,
                    defaultExpressionId,
                    BuildOverrideShapes(ctx, phonemeId, nameToIndex),
                    ctx.ActiveExpressionProvider);
                ctx.InputSourceRegistry.Register(slug, subId, source);
                _registeredPhonemeSubIds.Add(subId);
                _registeredTargetLayerInputs.Add(new TargetLayerInput(TargetLayer, composed));
            }

            if (_registeredPhonemeSubIds.Count == 0)
            {
                Debug.LogWarning(
                    "[ULipSyncAdapterBinding] 口形を解決できた音素が無いため、リップシンクのソースを登録しませんでした。"
                    + $"音素エントリの Expression 割り当てを確認してください。Slug='{Slug}'");
            }
        }

        /// <summary>
        /// Profile の Expression の <see cref="Expression.PhonemeOverrides"/> のうち、この音素を差し替えるものを
        /// BlendShape index 空間へ解決する。差し替えを持つ表情の有効レイヤー（<see cref="FacialProfile.GetEffectiveLayer"/>）の
        /// priority が高い順に並べる。
        /// </summary>
        private List<PhonemeOverrideShape> BuildOverrideShapes(
            in AdapterBuildContext ctx,
            string phonemeId,
            IReadOnlyDictionary<string, int> nameToIndex)
        {
            List<PhonemeOverrideShape> shapes = null;
            List<int> priorities = null;
            float maxWeight = FindMaxWeight(phonemeId);
            ReadOnlySpan<Expression> expressions = ctx.Profile.Expressions.Span;
            for (int i = 0; i < expressions.Length; i++)
            {
                Expression trigger = expressions[i];
                if (string.IsNullOrEmpty(trigger.Id)
                    || !trigger.TryGetPhonemeOverride(phonemeId, out string targetId))
                {
                    continue;
                }

                Expression? target = ctx.Profile.FindExpressionById(targetId);
                if (!target.HasValue)
                {
                    if (TryMarkWarningLogged($"override-not-found:{trigger.Id}:{phonemeId}:{targetId}"))
                    {
                        Debug.LogWarning(
                            $"[ULipSyncAdapterBinding] 表情 '{trigger.Name}' の音素 '{phonemeId}' の差し替え先 '{targetId}' が Profile にありません。"
                            + "この差し替えは無視します。");
                    }

                    continue;
                }

                float[] weights = new float[ctx.BlendShapeNames.Count];
                if (!TryFillExpressionSnapshotByExpression(phonemeId, target.Value, nameToIndex, maxWeight, weights))
                {
                    continue;
                }

                // 削除・改名済みのレイヤーを指す表情は emotion / 先頭レイヤーへフォールバックして動くので、
                // 差し替えの判定も同じ有効レイヤーで行う。
                string triggerLayer = ctx.Profile.GetEffectiveLayer(trigger);
                int priority = FindLayerPriority(ctx.Profile, triggerLayer);
                shapes ??= new List<PhonemeOverrideShape>();
                priorities ??= new List<int>();
                int insertAt = shapes.Count;
                while (insertAt > 0 && priorities[insertAt - 1] < priority)
                {
                    insertAt--;
                }

                shapes.Insert(insertAt, new PhonemeOverrideShape(trigger.Id, triggerLayer, target.Value.Id, weights));
                priorities.Insert(insertAt, priority);
            }

            return shapes;
        }

        private float FindMaxWeight(string phonemeId)
        {
            for (int i = 0; i < _phonemeEntries.Count; i++)
            {
                PhonemeEntryBase entry = _phonemeEntries[i];
                if (entry != null && string.Equals(entry.PhonemeId, phonemeId, StringComparison.Ordinal))
                {
                    return entry.MaxWeight;
                }
            }

            return 100f;
        }

        private static int FindLayerPriority(in FacialProfile profile, string layerName)
        {
            ReadOnlySpan<LayerDefinition> layers = profile.Layers.Span;
            for (int i = 0; i < layers.Length; i++)
            {
                if (string.Equals(layers[i].Name, layerName, StringComparison.Ordinal))
                {
                    return layers[i].Priority;
                }
            }

            return int.MinValue;
        }

        private enum ExpressionWarningCause
        {
            EmptyExpressionId,
            ExpressionNotFound,
            EmptyBlendShapeValues,
        }

        private void RollbackStartedResources()
        {
            if (_provider != null)
            {
                _provider.Dispose();
                _provider = null;
            }

            if (_inputSourceRegistry != null && _registeredPhonemeSubIds != null)
            {
                for (int i = _registeredPhonemeSubIds.Count - 1; i >= 0; i--)
                {
                    _inputSourceRegistry.Unregister(_registeredSlug, _registeredPhonemeSubIds[i]);
                }
            }

            _registeredPhonemeSubIds?.Clear();
            _registeredTargetLayerInputs?.Clear();
            _defaultExpressionIds?.Clear();
            _inputSourceRegistry = null;
            _registeredSlug = default;

            if (_eventBridge != null)
            {
                _eventBridge.Dispose();
                _eventBridge = null;
            }

            if (_blendShape != null)
            {
                if (_analyzer != null)
                {
                    _analyzer.onLipSyncUpdate.RemoveListener(_blendShape.OnLipSyncUpdate);
                }

                UnityEngine.Object.Destroy(_blendShape);
                _blendShape = null;
            }

            DestroyInputComponents();

            if (_analyzer != null)
            {
                _analyzer.onLipSyncUpdate.RemoveListener(OnAnalyzerLipSyncUpdate);
                UnityEngine.Object.Destroy(_analyzer);
                _analyzer = null;
            }

            if (_addedAudioSource && _audioSource != null)
            {
                UnityEngine.Object.Destroy(_audioSource);
            }

            _audioSource = null;
            _hostGameObject = null;
            _addedAudioSource = false;
            _swapPending = false;
            _voiceGate = null;
            _gateLayerNames = null;
            _facialController = null;
            _gateActive = false;
            _analyzerUpdated = false;
            _started = false;
        }
    }
}
