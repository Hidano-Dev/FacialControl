using System;
using System.Collections.Generic;
using Hidano.FacialControl.Adapters.ScriptableObject;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Editor.Variant;
using Hidano.FacialControl.Testing;
using NUnit.Framework;
using UnityEngine;

namespace Hidano.FacialControl.Tests.EditMode.Editor.Variant
{
    /// <summary>Profile Variant の合成テスト用の binding。実行時の状態と入れ子のリストを持つ。</summary>
    [Serializable]
    public sealed class VariantMergerTestBinding : AdapterBindingBase
    {
        [SerializeField] private int _port = 9000;
        [SerializeField] private List<string> _names = new List<string>();
        public string targetLayer = "emotion";

        [NonSerialized] public object RuntimeState;

        public int Port { get => _port; set => _port = value; }
        public List<string> Names => _names;
    }

    /// <summary>別の型の binding（型違いの上書きを当てない確認用）。</summary>
    [Serializable]
    public sealed class VariantMergerOtherTestBinding : AdapterBindingBase
    {
        public float gain = 1f;
    }

    [SmallTest]
    public class FacialCharacterProfileVariantMergerTests : SizedTestFixture
    {
        private readonly List<UnityEngine.Object> _created = new List<UnityEngine.Object>();

        [TearDown]
        public void TearDown()
        {
            for (int i = 0; i < _created.Count; i++)
            {
                if (_created[i] != null) UnityEngine.Object.DestroyImmediate(_created[i]);
            }

            _created.Clear();
        }

        private T Track<T>(T obj) where T : UnityEngine.Object
        {
            _created.Add(obj);
            return obj;
        }

        private FacialCharacterProfileSO CreateBase()
        {
            var baseProfile = Track(ScriptableObject.CreateInstance<FacialCharacterProfileSO>());
            baseProfile.name = "Base";
            baseProfile.Layers.Add(new LayerDefinitionSerializable { name = "emotion", priority = 0 });
            baseProfile.Layers.Add(new LayerDefinitionSerializable { name = "eye", priority = 1 });
            baseProfile.Expressions.Add(new ExpressionSerializable
            {
                id = "smile",
                name = "Smile",
                layer = "emotion",
                animationClip = Track(new AnimationClip { name = "smile-base" }),
                transitionDuration = 0.25f,
                suppressedExpressions = new List<string> { "angry" },
            });
            baseProfile.Expressions.Add(new ExpressionSerializable
            {
                id = "angry",
                name = "Angry",
                layer = "emotion",
                animationClip = Track(new AnimationClip { name = "angry-base" }),
                transitionDuration = 0.5f,
            });
            baseProfile.ReplaceAdapterBindings(new List<AdapterBindingBase>
            {
                new VariantMergerTestBinding { Slug = "osc", Port = 9000, Names = { "a", "b" } },
            });
            return baseProfile;
        }

        private FacialCharacterProfileVariantSO CreateVariant(FacialCharacterProfileSO baseProfile)
        {
            var variant = Track(ScriptableObject.CreateInstance<FacialCharacterProfileVariantSO>());
            variant.name = "Variant";
            variant.BaseProfile = baseProfile;
            FacialCharacterProfileVariantMerger.Sync(variant);
            return variant;
        }

        [Test]
        public void Sync_NoOverrides_CopiesBaseValuesWithoutSharingInstances()
        {
            var baseProfile = CreateBase();

            var variant = CreateVariant(baseProfile);

            Assert.That(variant.Layers.Count, Is.EqualTo(2));
            Assert.That(variant.Expressions.Count, Is.EqualTo(2));
            Assert.That(variant.Expressions[0].id, Is.EqualTo("smile"));
            Assert.That(variant.Expressions[0].animationClip, Is.SameAs(baseProfile.Expressions[0].animationClip));
            Assert.That(variant.Expressions[0], Is.Not.SameAs(baseProfile.Expressions[0]));
            Assert.That(variant.Expressions[0].suppressedExpressions, Is.Not.SameAs(baseProfile.Expressions[0].suppressedExpressions));
            Assert.That(variant.AdapterBindings.Count, Is.EqualTo(1));
            Assert.That(variant.AdapterBindings[0], Is.Not.SameAs(baseProfile.AdapterBindings[0]));
        }

        [Test]
        public void Sync_BaseBindingHasRuntimeState_VariantBindingDoesNotShareIt()
        {
            var baseProfile = CreateBase();
            ((VariantMergerTestBinding)baseProfile.AdapterBindings[0]).RuntimeState = new object();

            var variant = CreateVariant(baseProfile);

            var binding = (VariantMergerTestBinding)variant.AdapterBindings[0];
            Assert.That(binding.RuntimeState, Is.Null);
            Assert.That(binding.Names, Is.Not.SameAs(((VariantMergerTestBinding)baseProfile.AdapterBindings[0]).Names));
            Assert.That(binding.Names, Is.EqualTo(new[] { "a", "b" }));
        }

        [Test]
        public void Sync_EditOnNonOverriddenField_RevertsToBase()
        {
            var baseProfile = CreateBase();
            var variant = CreateVariant(baseProfile);

            variant.Expressions[0].transitionDuration = 0.9f;
            variant.Expressions[0].animationClip = Track(new AnimationClip());
            FacialCharacterProfileVariantMerger.Sync(variant);

            Assert.That(variant.Expressions[0].transitionDuration, Is.EqualTo(0.25f));
            Assert.That(variant.Expressions[0].animationClip, Is.SameAs(baseProfile.Expressions[0].animationClip));
        }

        [Test]
        public void Sync_AnimationClipOverridden_KeepsVariantClipAndFollowsBaseForOtherFields()
        {
            var baseProfile = CreateBase();
            var variant = CreateVariant(baseProfile);
            FacialCharacterProfileVariantMerger.GetOrAddExpressionOverride(variant, "smile").overrideAnimationClip = true;
            var variantClip = Track(new AnimationClip { name = "smile-variant" });
            variant.Expressions[0].animationClip = variantClip;

            baseProfile.Expressions[0].transitionDuration = 0.75f;
            FacialCharacterProfileVariantMerger.Sync(variant);

            Assert.That(variant.Expressions[0].animationClip, Is.SameAs(variantClip));
            Assert.That(variant.Expressions[0].transitionDuration, Is.EqualTo(0.75f));
            Assert.That(baseProfile.Expressions[0].animationClip.name, Is.EqualTo("smile-base"));
        }

        [Test]
        public void Sync_TransitionAndSuppressedOverridden_KeepVariantValues()
        {
            var baseProfile = CreateBase();
            var variant = CreateVariant(baseProfile);
            var record = FacialCharacterProfileVariantMerger.GetOrAddExpressionOverride(variant, "smile");
            record.overrideTransition = true;
            record.overrideSuppressedExpressions = true;
            variant.Expressions[0].transitionDuration = 0.1f;
            variant.Expressions[0].suppressedExpressions = new List<string>();

            baseProfile.Expressions[0].suppressedExpressions.Add("other");
            FacialCharacterProfileVariantMerger.Sync(variant);

            Assert.That(variant.Expressions[0].transitionDuration, Is.EqualTo(0.1f));
            Assert.That(variant.Expressions[0].suppressedExpressions, Is.Empty);
        }

        [Test]
        public void Sync_OverrideTurnedOff_RevertsToBase()
        {
            var baseProfile = CreateBase();
            var variant = CreateVariant(baseProfile);
            var record = FacialCharacterProfileVariantMerger.GetOrAddExpressionOverride(variant, "smile");
            record.overrideTransition = true;
            variant.Expressions[0].transitionDuration = 0.1f;
            FacialCharacterProfileVariantMerger.Sync(variant);

            record.overrideTransition = false;
            FacialCharacterProfileVariantMerger.Sync(variant);

            Assert.That(variant.Expressions[0].transitionDuration, Is.EqualTo(0.25f));
        }

        [Test]
        public void Sync_BaseAddsAndRemovesExpressions_VariantFollowsStructure()
        {
            var baseProfile = CreateBase();
            var variant = CreateVariant(baseProfile);

            baseProfile.Expressions.RemoveAt(1);
            baseProfile.Expressions.Add(new ExpressionSerializable { id = "sad", name = "Sad", layer = "emotion" });
            FacialCharacterProfileVariantMerger.Sync(variant);

            Assert.That(variant.Expressions.ConvertAll(e => e.id), Is.EqualTo(new[] { "smile", "sad" }));
        }

        [Test]
        public void Sync_BaseRenamesOverriddenExpressionId_KeepsOrphanOverrideWithValue()
        {
            var baseProfile = CreateBase();
            var variant = CreateVariant(baseProfile);
            FacialCharacterProfileVariantMerger.GetOrAddExpressionOverride(variant, "smile").overrideAnimationClip = true;
            var variantClip = Track(new AnimationClip { name = "smile-variant" });
            variant.Expressions[0].animationClip = variantClip;
            FacialCharacterProfileVariantMerger.Sync(variant);

            baseProfile.Expressions[0].id = "smile-2";
            FacialCharacterProfileVariantMerger.Sync(variant);

            var orphans = FacialCharacterProfileVariantMerger.FindOrphanExpressionOverrides(variant);
            Assert.That(orphans.Count, Is.EqualTo(1));
            Assert.That(orphans[0].expressionId, Is.EqualTo("smile"));
            Assert.That(orphans[0].animationClip, Is.SameAs(variantClip));
            Assert.That(variant.Expressions[0].animationClip, Is.SameAs(baseProfile.Expressions[0].animationClip));

            // 付け直すと Variant の clip が戻る。
            FacialCharacterProfileVariantMerger.RelinkExpressionOverride(variant, orphans[0], "smile-2");
            FacialCharacterProfileVariantMerger.Sync(variant);
            Assert.That(variant.Expressions[0].animationClip, Is.SameAs(variantClip));
        }

        [Test]
        public void Sync_BindingFieldOverridden_AppliesOnlyThatField()
        {
            var baseProfile = CreateBase();
            var variant = CreateVariant(baseProfile);
            FacialCharacterProfileVariantMerger.SetAdapterBindingFieldOverridden(variant, "osc", "_port", true);
            ((VariantMergerTestBinding)variant.AdapterBindings[0]).Port = 9100;
            ((VariantMergerTestBinding)variant.AdapterBindings[0]).targetLayer = "edited-but-not-overridden";

            var baseBinding = (VariantMergerTestBinding)baseProfile.AdapterBindings[0];
            baseBinding.Names.Add("c");
            baseBinding.Port = 9001;
            FacialCharacterProfileVariantMerger.Sync(variant);

            var binding = (VariantMergerTestBinding)variant.AdapterBindings[0];
            Assert.That(binding.Port, Is.EqualTo(9100));
            Assert.That(binding.targetLayer, Is.EqualTo("emotion"));
            Assert.That(binding.Names, Is.EqualTo(new[] { "a", "b", "c" }));
        }

        [Test]
        public void Sync_ListFieldOverridden_ReplacesWholeList()
        {
            var baseProfile = CreateBase();
            var variant = CreateVariant(baseProfile);
            FacialCharacterProfileVariantMerger.SetAdapterBindingFieldOverridden(variant, "osc", "_names", true);
            ((VariantMergerTestBinding)variant.AdapterBindings[0]).Names.Clear();
            ((VariantMergerTestBinding)variant.AdapterBindings[0]).Names.Add("x");

            ((VariantMergerTestBinding)baseProfile.AdapterBindings[0]).Names.Add("c");
            FacialCharacterProfileVariantMerger.Sync(variant);

            Assert.That(((VariantMergerTestBinding)variant.AdapterBindings[0]).Names, Is.EqualTo(new[] { "x" }));
        }

        [Test]
        public void Sync_DisabledOverridden_DisablesOnlyInVariant()
        {
            var baseProfile = CreateBase();
            var variant = CreateVariant(baseProfile);
            FacialCharacterProfileVariantMerger.SetAdapterBindingFieldOverridden(variant, "osc", nameof(AdapterBindingBase.Disabled), true);
            variant.AdapterBindings[0].Disabled = true;

            FacialCharacterProfileVariantMerger.Sync(variant);

            Assert.That(variant.AdapterBindings[0].Disabled, Is.True);
            Assert.That(baseProfile.AdapterBindings[0].Disabled, Is.False);
        }

        [Test]
        public void Sync_BaseBindingTypeChanged_DoesNotApplyOverrideOfOtherType()
        {
            var baseProfile = CreateBase();
            var variant = CreateVariant(baseProfile);
            FacialCharacterProfileVariantMerger.SetAdapterBindingFieldOverridden(variant, "osc", "_port", true);
            FacialCharacterProfileVariantMerger.Sync(variant);

            baseProfile.ReplaceAdapterBindings(new List<AdapterBindingBase> { new VariantMergerOtherTestBinding { Slug = "osc", gain = 2f } });
            FacialCharacterProfileVariantMerger.Sync(variant);

            Assert.That(variant.AdapterBindings[0], Is.TypeOf<VariantMergerOtherTestBinding>());
            Assert.That(((VariantMergerOtherTestBinding)variant.AdapterBindings[0]).gain, Is.EqualTo(2f));
        }

        [Test]
        public void Sync_ClipLessExpressionSnapshotChangedInBase_FollowsBase()
        {
            var baseProfile = CreateBase();
            baseProfile.Expressions[0].animationClip = null;
            baseProfile.Expressions[0].cachedSnapshot = new Hidano.FacialControl.Adapters.Json.Dto.ExpressionSnapshotDto();
            var variant = CreateVariant(baseProfile);
            FacialCharacterProfileVariantMerger.Sync(variant);

            baseProfile.Expressions[0].cachedSnapshot = new Hidano.FacialControl.Adapters.Json.Dto.ExpressionSnapshotDto
            {
                blendShapes = new List<Hidano.FacialControl.Adapters.Json.Dto.BlendShapeSnapshotDto>
                {
                    new Hidano.FacialControl.Adapters.Json.Dto.BlendShapeSnapshotDto { name = "mouth", value = 0.5f },
                },
            };
            FacialCharacterProfileVariantMerger.Sync(variant);

            Assert.That(variant.Expressions[0].animationClip, Is.Null);
            Assert.That(variant.Expressions[0].cachedSnapshot.blendShapes.Count, Is.EqualTo(1));
            Assert.That(variant.Expressions[0].cachedSnapshot, Is.Not.SameAs(baseProfile.Expressions[0].cachedSnapshot));
        }

        [Test]
        public void Sync_Repeated_KeepsOverrideRecordInstances()
        {
            var baseProfile = CreateBase();
            var variant = CreateVariant(baseProfile);
            FacialCharacterProfileVariantMerger.SetAdapterBindingFieldOverridden(variant, "osc", "_port", true);
            var bindings = new List<AdapterBindingBase>(variant.AdapterBindings) { new VariantMergerOtherTestBinding { Slug = "extra" } };
            variant.ReplaceAdapterBindings(bindings);
            FacialCharacterProfileVariantMerger.Sync(variant);
            var inheritedValues = variant.FindAdapterBindingOverride("osc").values;
            var added = variant.AdapterBindingOverrides.Find(r => r.added);
            var addedValues = added.values;
            var materialized = new List<AdapterBindingBase>(variant.AdapterBindings);

            FacialCharacterProfileVariantMerger.Sync(variant);

            // SerializeReference の参照 ID が変わらないよう、値が同じならインスタンスを使い続ける。
            Assert.That(variant.FindAdapterBindingOverride("osc").values, Is.SameAs(inheritedValues));
            Assert.That(variant.AdapterBindingOverrides.Find(r => r.added), Is.SameAs(added));
            Assert.That(added.values, Is.SameAs(addedValues));
            Assert.That(variant.AdapterBindings[0], Is.SameAs(materialized[0]));
            Assert.That(variant.AdapterBindings[1], Is.SameAs(materialized[1]));
        }

        [Test]
        public void Sync_VariantOnlyBindingWithUnresolvedType_KeepsRecord()
        {
            var baseProfile = CreateBase();
            var variant = CreateVariant(baseProfile);
            // 型を解決できなかった Variant だけの binding（SerializeReference が null で読まれた状態）。
            // 記録の values も実体も、読み込み時に null になる。
            variant.AdapterBindingOverrides.Add(new AdapterBindingOverrideSerializable { slug = "lipsync", added = true, values = null });
            variant.ReplaceAdapterBindings(new List<AdapterBindingBase>(variant.AdapterBindings) { null });

            FacialCharacterProfileVariantMerger.Sync(variant);
            FacialCharacterProfileVariantMerger.Sync(variant);

            Assert.That(variant.AdapterBindings.Count, Is.EqualTo(2));
            Assert.That(variant.AdapterBindings[1], Is.Null);
            Assert.That(variant.AdapterBindingOverrides.FindAll(r => r.added && r.slug == "lipsync").Count, Is.EqualTo(1));
        }

        [Test]
        public void Sync_BaseBindingTypeChanged_KeepsOverrideValues()
        {
            var baseProfile = CreateBase();
            var variant = CreateVariant(baseProfile);
            FacialCharacterProfileVariantMerger.SetAdapterBindingFieldOverridden(variant, "osc", "_port", true);
            ((VariantMergerTestBinding)variant.AdapterBindings[0]).Port = 9100;
            FacialCharacterProfileVariantMerger.Sync(variant);

            baseProfile.ReplaceAdapterBindings(new List<AdapterBindingBase> { new VariantMergerOtherTestBinding { Slug = "osc" } });
            FacialCharacterProfileVariantMerger.Sync(variant);
            FacialCharacterProfileVariantMerger.Sync(variant);

            var values = variant.FindAdapterBindingOverride("osc").values;
            Assert.That(values, Is.TypeOf<VariantMergerTestBinding>());
            Assert.That(((VariantMergerTestBinding)values).Port, Is.EqualTo(9100));
        }

        [Test]
        public void Sync_BaseBindingsShareSlug_DoNotApplyOrAcceptOverrides()
        {
            var baseProfile = CreateBase();
            var variant = CreateVariant(baseProfile);
            FacialCharacterProfileVariantMerger.SetAdapterBindingFieldOverridden(variant, "osc", "_port", true);
            ((VariantMergerTestBinding)variant.AdapterBindings[0]).Port = 9100;
            FacialCharacterProfileVariantMerger.Sync(variant);

            baseProfile.ReplaceAdapterBindings(new List<AdapterBindingBase>
            {
                new VariantMergerTestBinding { Slug = "osc", Port = 9000 },
                new VariantMergerTestBinding { Slug = "osc", Port = 9001 },
                new VariantMergerTestBinding { Slug = "", Port = 9002 },
            });
            FacialCharacterProfileVariantMerger.Sync(variant);
            FacialCharacterProfileVariantMerger.SetAdapterBindingFieldOverridden(variant, "", "_port", true);
            FacialCharacterProfileVariantMerger.Sync(variant);

            Assert.That(((VariantMergerTestBinding)variant.AdapterBindings[0]).Port, Is.EqualTo(9000));
            Assert.That(((VariantMergerTestBinding)variant.AdapterBindings[1]).Port, Is.EqualTo(9001));
            Assert.That(((VariantMergerTestBinding)variant.AdapterBindings[2]).Port, Is.EqualTo(9002));
            Assert.That(variant.AdapterBindingOverrides.Exists(r => r != null && !r.added && string.IsNullOrEmpty(r.slug)), Is.False);
            // Slug が一意に戻れば上書きの値がまた当たるよう、記録は残す。
            Assert.That(((VariantMergerTestBinding)variant.FindAdapterBindingOverride("osc").values).Port, Is.EqualTo(9100));
        }

        [Test]
        public void Sync_BaseHasNullBindingBeforeValidOne_DoesNotDuplicateBindings()
        {
            var baseProfile = CreateBase();
            baseProfile.ReplaceAdapterBindings(new List<AdapterBindingBase>
            {
                null,
                new VariantMergerTestBinding { Slug = "osc" },
            });
            var variant = CreateVariant(baseProfile);

            FacialCharacterProfileVariantMerger.Sync(variant);
            FacialCharacterProfileVariantMerger.Sync(variant);

            Assert.That(variant.AdapterBindings.Count, Is.EqualTo(2));
            Assert.That(variant.AdapterBindings[0], Is.Null);
            Assert.That(variant.AdapterBindings[1].Slug, Is.EqualTo("osc"));
            Assert.That(variant.AdapterBindingOverrides, Is.Empty);
        }

        [Test]
        public void Sync_VariantOnlyBinding_IsKeptAfterBaseBindings()
        {
            var baseProfile = CreateBase();
            var variant = CreateVariant(baseProfile);
            var bindings = new List<AdapterBindingBase>(variant.AdapterBindings)
            {
                new VariantMergerOtherTestBinding { Slug = "extra", gain = 3f },
            };
            variant.ReplaceAdapterBindings(bindings);

            FacialCharacterProfileVariantMerger.Sync(variant);
            baseProfile.ReplaceAdapterBindings(new List<AdapterBindingBase>
            {
                new VariantMergerTestBinding { Slug = "osc" },
                new VariantMergerTestBinding { Slug = "osc-2" },
            });
            FacialCharacterProfileVariantMerger.Sync(variant);

            Assert.That(variant.AdapterBindings.Count, Is.EqualTo(3));
            Assert.That(variant.AdapterBindings[2].Slug, Is.EqualTo("extra"));
            Assert.That(((VariantMergerOtherTestBinding)variant.AdapterBindings[2]).gain, Is.EqualTo(3f));
            Assert.That(variant.AdapterBindings[1].Slug, Is.EqualTo("osc-2"));
        }

        [Test]
        public void Sync_VariantOnlyBindingRemoved_IsDroppedFromRecords()
        {
            var baseProfile = CreateBase();
            var variant = CreateVariant(baseProfile);
            var bindings = new List<AdapterBindingBase>(variant.AdapterBindings)
            {
                new VariantMergerOtherTestBinding { Slug = "extra" },
            };
            variant.ReplaceAdapterBindings(bindings);
            FacialCharacterProfileVariantMerger.Sync(variant);

            variant.ReplaceAdapterBindings(new List<AdapterBindingBase> { variant.AdapterBindings[0] });
            FacialCharacterProfileVariantMerger.Sync(variant);

            Assert.That(variant.AdapterBindings.Count, Is.EqualTo(1));
            Assert.That(variant.AdapterBindingOverrides.Exists(r => r.added), Is.False);
        }

        [Test]
        public void FindDuplicateSlugs_VariantOnlyBindingCollidesWithBase_ReportsSlug()
        {
            var baseProfile = CreateBase();
            var variant = CreateVariant(baseProfile);
            var bindings = new List<AdapterBindingBase>(variant.AdapterBindings)
            {
                new VariantMergerOtherTestBinding { Slug = "extra" },
            };
            variant.ReplaceAdapterBindings(bindings);
            FacialCharacterProfileVariantMerger.Sync(variant);

            // base 側に後から同じ Slug が増えた。
            baseProfile.ReplaceAdapterBindings(new List<AdapterBindingBase>
            {
                new VariantMergerTestBinding { Slug = "osc" },
                new VariantMergerTestBinding { Slug = "extra" },
            });
            FacialCharacterProfileVariantMerger.Sync(variant);

            Assert.That(FacialCharacterProfileVariantMerger.FindDuplicateSlugs(variant), Is.EqualTo(new[] { "extra" }));
        }

        [Test]
        public void FindOrphanAdapterBindingOverrides_BaseSlugRenamed_ReportsOverride()
        {
            var baseProfile = CreateBase();
            var variant = CreateVariant(baseProfile);
            FacialCharacterProfileVariantMerger.SetAdapterBindingFieldOverridden(variant, "osc", "_port", true);
            FacialCharacterProfileVariantMerger.Sync(variant);

            baseProfile.AdapterBindings[0].Slug = "osc-renamed";
            FacialCharacterProfileVariantMerger.Sync(variant);

            var orphans = FacialCharacterProfileVariantMerger.FindOrphanAdapterBindingOverrides(variant);
            Assert.That(orphans.Count, Is.EqualTo(1));
            Assert.That(orphans[0].slug, Is.EqualTo("osc"));
        }

        [Test]
        public void RelinkAdapterBindingOverride_ToRenamedSlug_RestoresOverriddenValue()
        {
            var baseProfile = CreateBase();
            var variant = CreateVariant(baseProfile);
            FacialCharacterProfileVariantMerger.SetAdapterBindingFieldOverridden(variant, "osc", "_port", true);
            ((VariantMergerTestBinding)variant.AdapterBindings[0]).Port = 9100;
            FacialCharacterProfileVariantMerger.Sync(variant);
            baseProfile.AdapterBindings[0].Slug = "osc-renamed";
            FacialCharacterProfileVariantMerger.Sync(variant);
            Assert.That(((VariantMergerTestBinding)variant.AdapterBindings[0]).Port, Is.EqualTo(9000));

            var orphan = FacialCharacterProfileVariantMerger.FindOrphanAdapterBindingOverrides(variant)[0];
            FacialCharacterProfileVariantMerger.RelinkAdapterBindingOverride(variant, orphan, "osc-renamed");
            FacialCharacterProfileVariantMerger.Sync(variant);

            Assert.That(((VariantMergerTestBinding)variant.AdapterBindings[0]).Port, Is.EqualTo(9100));
            Assert.That(variant.AdapterBindings[0].Slug, Is.EqualTo("osc-renamed"));
            Assert.That(FacialCharacterProfileVariantMerger.FindOrphanAdapterBindingOverrides(variant), Is.Empty);
        }

        [Test]
        public void FindMissingSuppressedExpressionIds_OverriddenListHasUnknownId_ReportsIt()
        {
            var baseProfile = CreateBase();
            var variant = CreateVariant(baseProfile);
            FacialCharacterProfileVariantMerger.GetOrAddExpressionOverride(variant, "smile").overrideSuppressedExpressions = true;
            variant.Expressions[0].suppressedExpressions = new List<string> { "angry", "ghost" };
            FacialCharacterProfileVariantMerger.Sync(variant);

            var missing = FacialCharacterProfileVariantMerger.FindMissingSuppressedExpressionIds(variant);

            Assert.That(missing.Count, Is.EqualTo(1));
            Assert.That(missing[0].expressionId, Is.EqualTo("smile"));
            Assert.That(missing[0].missingId, Is.EqualTo("ghost"));
        }

        [Test]
        public void Sync_GazeAndBaseExpression_FollowBaseUnlessOverridden()
        {
            var baseProfile = CreateBase();
            var variant = CreateVariant(baseProfile);
            variant.OverrideGaze = true;
            variant.GazeChannels[0].lookUpAngle = 30f;

            baseProfile.GazeChannels[0].lookUpAngle = 20f;
            var baseClip = Track(new AnimationClip());
            baseProfile.BaseExpression.animationClip = baseClip;
            FacialCharacterProfileVariantMerger.Sync(variant);

            Assert.That(variant.GazeChannels[0].lookUpAngle, Is.EqualTo(30f));
            Assert.That(variant.BaseExpression.animationClip, Is.SameAs(baseClip));
            Assert.That(variant.BaseExpression, Is.Not.SameAs(baseProfile.BaseExpression));
        }

        [Test]
        public void Sync_ReferenceModel_FollowsBaseUnlessOverridden()
        {
            var baseProfile = CreateBase();
            var model = Track(new GameObject("model"));
            baseProfile.ReferenceModel = model;
            var variant = CreateVariant(baseProfile);
            Assert.That(variant.ReferenceModel, Is.SameAs(model));

            var other = Track(new GameObject("other"));
            variant.OverrideReferenceModel = true;
            variant.ReferenceModel = other;
            FacialCharacterProfileVariantMerger.Sync(variant);

            Assert.That(variant.ReferenceModel, Is.SameAs(other));
        }

        [Test]
        public void Sync_BaseIsVariant_DoesNothing()
        {
            var baseProfile = CreateBase();
            var first = CreateVariant(baseProfile);
            var second = Track(ScriptableObject.CreateInstance<FacialCharacterProfileVariantSO>());
            second.BaseProfile = first;

            bool synced = FacialCharacterProfileVariantMerger.Sync(second);

            Assert.That(synced, Is.False);
            Assert.That(second.HasUsableBase, Is.False);
            Assert.That(second.Expressions, Is.Empty);
        }
    }
}
