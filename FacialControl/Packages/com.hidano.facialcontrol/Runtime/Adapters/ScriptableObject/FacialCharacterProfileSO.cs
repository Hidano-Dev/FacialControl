using System;
using System.Collections.Generic;
using System.IO;
using Hidano.FacialControl.Adapters.FileSystem;
using Hidano.FacialControl.Adapters.Json;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Models;
using UnityEngine;
using GazeChannel = Hidano.FacialControl.Adapters.ScriptableObject.GazeChannel;

namespace Hidano.FacialControl.Adapters.ScriptableObject.Serializable
{
    [CreateAssetMenu(fileName = "NewFacialCharacterProfile", menuName = "FacialControl/Facial Character Profile")]
    public class FacialCharacterProfileSO : UnityEngine.ScriptableObject, IFacialCharacterProfile, ISerializationCallbackReceiver
    {
        public const string StreamingAssetsRootFolder = "FacialControl";
        public const string ProfileJsonFileName = "profile.json";

        [SerializeField] protected string _schemaVersion = SystemTextJsonParser.SchemaVersionV2;
        [SerializeField] protected List<LayerDefinitionSerializable> _layers = new List<LayerDefinitionSerializable>();
        [SerializeField] protected List<ExpressionSerializable> _expressions = new List<ExpressionSerializable>();
        [SerializeField] protected BaseExpressionSerializable _baseExpression = new BaseExpressionSerializable();
        [SerializeField] protected List<string> _rendererPaths = new List<string>();
        [SerializeField] protected List<GazeChannel> _gazeChannels = new List<GazeChannel>
        {
            new GazeChannel { id = "gaze" }
        };
        [SerializeField, HideInInspector] protected List<LegacyGazeConfigEntry> _legacyGazeConfigs;
        [NonSerialized] private List<string> _migratedLegacyGazeConfigIds;
        [NonSerialized] private bool _legacyMigrationDetected;
        [NonSerialized] private bool _legacyMigrationWarningIssued;
        [NonSerialized] private List<string> _unusedLegacyIds;
        [NonSerialized] private bool _unusedLegacyDetected;
        [NonSerialized] private bool _unusedLegacyWarning;
        // getter が異常時に返す保存されない既定値（getter からシリアライズ対象を書き換えないため）。
        [NonSerialized] private List<GazeChannel> _fallbackGazeChannels;
        [NonSerialized] private List<GazeChannel> _fallbackGazeSource;
        [NonSerialized] private int _fallbackGazeSourceCount;
        [NonSerialized] private GazeChannel _fallbackGazeSourceHead;
        [NonSerialized] private BaseExpressionSerializable _fallbackBaseExpression;
        [SerializeReference] protected List<AdapterBindingBase> _adapterBindings = new List<AdapterBindingBase>();

#if UNITY_EDITOR
        [SerializeField] protected GameObject _referenceModel;
        public GameObject ReferenceModel { get => _referenceModel; set => _referenceModel = value; }
#endif

        public string CharacterAssetName => name;
        public string SchemaVersion { get => _schemaVersion; set => _schemaVersion = value; }
        public List<LayerDefinitionSerializable> Layers => _layers;
        public List<ExpressionSerializable> Expressions => _expressions;
        /// <summary>
        /// ベース表情。読むだけでシリアライズ対象のフィールドを書き換えない。
        /// 既定値の補完は <see cref="OnAfterDeserialize"/> で行い、コードから null を入れた異常時だけ
        /// 保存されない空の値を返す。
        /// </summary>
        public BaseExpressionSerializable BaseExpression
            => _baseExpression ?? (_fallbackBaseExpression ??= new BaseExpressionSerializable());

        public List<string> RendererPaths => _rendererPaths;

        /// <summary>
        /// 目線チャネル。読むだけでシリアライズ対象のフィールドを書き換えない。
        /// 既定チャネル (id "gaze") の補完は <see cref="OnAfterDeserialize"/> で行い、
        /// コードから組んだデータで先頭が欠けている・id が "gaze" でない異常時だけ、先頭を補正した
        /// 保存されないコピーを返す（2 本目以降のチャネルはそのまま残す）。
        /// </summary>
        public IReadOnlyList<GazeChannel> GazeChannels
        {
            get
            {
                if (_gazeChannels != null
                    && _gazeChannels.Count > 0
                    && _gazeChannels[0] != null
                    && string.Equals(_gazeChannels[0].id, "gaze", StringComparison.Ordinal))
                {
                    return _gazeChannels;
                }

                return GetNormalizedGazeChannelsView();
            }
        }

        /// <summary>
        /// 異常時の補正ビュー。元のリストと先頭要素が変わらない限り同じインスタンスを返し、
        /// 毎フレームの読み出しで確保しない。
        /// </summary>
        private List<GazeChannel> GetNormalizedGazeChannelsView()
        {
            int count = _gazeChannels != null ? _gazeChannels.Count : 0;
            GazeChannel head = count > 0 ? _gazeChannels[0] : null;
            if (_fallbackGazeChannels != null
                && ReferenceEquals(_fallbackGazeSource, _gazeChannels)
                && _fallbackGazeSourceCount == count
                && ReferenceEquals(_fallbackGazeSourceHead, head))
            {
                return _fallbackGazeChannels;
            }

            var view = new List<GazeChannel>(Math.Max(1, count));
            GazeChannel normalizedHead = head != null ? head.Clone() : CreateDefaultGazeChannel();
            normalizedHead.id = "gaze";
            view.Add(normalizedHead);
            for (int i = 1; i < count; i++)
            {
                view.Add(_gazeChannels[i]);
            }

            _fallbackGazeChannels = view;
            _fallbackGazeSource = _gazeChannels;
            _fallbackGazeSourceCount = count;
            _fallbackGazeSourceHead = head;
            return view;
        }
        public bool HasLegacyGazeConfigs => _legacyMigrationDetected;

        /// <summary>
        /// 旧 SO スキーマの移行データが復元されたかを示す。
        /// 旧データは自動変換せず、呼び出し側が警告して読み捨てるために使用する。
        /// </summary>

        /// <summary>
        /// 旧 _gazeConfigs YAML を新しい gaze channel へ一度だけ移行し、読み込んだデータの既定値を補う。
        /// </summary>
        /// <remarks>
        /// 既定値の補完はアセット読み込み・<c>SerializedObject.ApplyModifiedProperties</c> の直後に
        /// ここで一度だけ行い、getter や Inspector の描画ではデータを書き換えない。
        /// UnityEngine.Object の参照（AnimationClip 等）はこの時点で解決済みとは限らないため見ない。
        /// </remarks>
        public void OnAfterDeserialize()
        {
            MigrateLegacyGazeConfigs();
            NormalizeDeserializedData();
        }

        private void NormalizeDeserializedData()
        {
            // 目線: 先頭は常に既定チャネル "gaze"。
            if (_gazeChannels == null)
                _gazeChannels = new List<GazeChannel>();
            if (_gazeChannels.Count == 0)
                _gazeChannels.Add(CreateDefaultGazeChannel());
            else if (_gazeChannels[0] == null)
                _gazeChannels[0] = CreateDefaultGazeChannel();
            if (!string.Equals(_gazeChannels[0].id, "gaze", StringComparison.Ordinal))
                _gazeChannels[0].id = "gaze";

            // ベース表情: 未設定でも空の snapshot を持つ。
            if (_baseExpression == null)
                _baseExpression = new BaseExpressionSerializable();
            _baseExpression.EnsureCachedSnapshot();
        }

        private void MigrateLegacyGazeConfigs()
        {
            if (_legacyGazeConfigs == null || _legacyGazeConfigs.Count == 0)
                return;

            _legacyMigrationDetected = true;
            _migratedLegacyGazeConfigIds = new List<string>(_legacyGazeConfigs.Count);
            for (int i = 0; i < _legacyGazeConfigs.Count; i++)
            {
                var legacy = _legacyGazeConfigs[i];
                if (legacy == null) continue;
                _migratedLegacyGazeConfigIds.Add(legacy.expressionId ?? string.Empty);
            }

            var legacyEntries = new List<LegacyGazeConfigEntry>(_legacyGazeConfigs);

            if (_gazeChannels == null)
                _gazeChannels = new List<GazeChannel>();

            // The old root list was the source of truth. Replace the default
            // channel list with its entries, preserving every legacy setting.
            _gazeChannels.Clear();
            _gazeChannels.Add(CreateDefaultGazeChannel());

            foreach (var legacy in legacyEntries)
            {
                if (legacy == null) continue;
                var migrated = legacy.ToChannel();
                if (string.Equals(migrated.id, "gaze", StringComparison.Ordinal))
                    _gazeChannels[0] = migrated;
                else
                    _gazeChannels.Add(migrated);
            }

            // Keep the new marker field as an empty serialized list. This makes the
            // old key disappear on the next save while retaining the migration signal
            // for this load, and prevents the old object graph from being serialized.
            _legacyGazeConfigs.Clear();
            if (!_legacyMigrationWarningIssued)
            {
                _legacyMigrationWarningIssued = true;
                Debug.LogWarning($"{name}: 旧 _gazeConfigs を gaze.channels へ移行しました。移行ガイドを確認し、アセットを保存してください。");
            }
        }

        public void OnBeforeSerialize() { }

        public IReadOnlyList<AdapterBindingBase> AdapterBindings => _adapterBindings;

        /// <summary>Profile Variant の合成 (HID-540) が目線チャネルを差し替える。</summary>
        internal void ReplaceGazeChannels(List<GazeChannel> channels)
        {
            _gazeChannels = channels ?? new List<GazeChannel>();
        }

        /// <summary>Profile Variant の合成 (HID-540) がベース表情を差し替える。</summary>
        internal void ReplaceBaseExpression(BaseExpressionSerializable baseExpression)
        {
            _baseExpression = baseExpression ?? new BaseExpressionSerializable();
        }

        /// <summary>Profile Variant の合成 (HID-540) が Adapter Binding の一覧を差し替える。</summary>
        internal void ReplaceAdapterBindings(List<AdapterBindingBase> bindings)
        {
            _adapterBindings = bindings ?? new List<AdapterBindingBase>();
        }

        /// <summary>Profile Variant の合成 (HID-540) がレイヤーを差し替える。</summary>
        internal void ReplaceLayers(List<LayerDefinitionSerializable> layers)
        {
            _layers = layers ?? new List<LayerDefinitionSerializable>();
        }

        /// <summary>Profile Variant の合成 (HID-540) が表情を差し替える。</summary>
        internal void ReplaceExpressions(List<ExpressionSerializable> expressions)
        {
            _expressions = expressions ?? new List<ExpressionSerializable>();
        }

        /// <summary>Profile Variant の合成 (HID-540) が RendererPath を差し替える。</summary>
        internal void ReplaceRendererPaths(List<string> rendererPaths)
        {
            _rendererPaths = rendererPaths ?? new List<string>();
        }

        private static GazeChannel CreateDefaultGazeChannel()
        {
            return new GazeChannel { id = "gaze" };
        }

        public virtual FacialProfile BuildFallbackProfile()
        {
            return FacialCharacterProfileConverter.ToFacialProfile(
                schemaVersion: _schemaVersion,
                layers: _layers,
                expressions: _expressions,
                rendererPaths: _rendererPaths,
                // StreamingAssets の profile.json が未生成でも SO の bake 済みベース表情を適用する。
                baseExpression: BaseExpression.EnsureCachedSnapshot().blendShapes);
        }

        public static string GetStreamingAssetsProfilePath(string assetName)
        {
            if (string.IsNullOrWhiteSpace(assetName)) return null;
            return Path.Combine(UnityEngine.Application.streamingAssetsPath, StreamingAssetsRootFolder, assetName, ProfileJsonFileName);
        }

        public virtual FacialProfile LoadProfile()
        {
            string path = GetStreamingAssetsProfilePath(CharacterAssetName);
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return BuildFallbackProfile();
            try
            {
                var repo = new FileProfileRepository(new SystemTextJsonParser());
                return repo.LoadProfile(path);
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning(name + ": StreamingAssets JSON load failed, using SO data. " + ex.Message);
                return BuildFallbackProfile();
            }
        }
    }
}
