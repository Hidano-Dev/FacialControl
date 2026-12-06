using System.Runtime.CompilerServices;

// Profile Variant (HID-540) の合成は Editor で行い、Variant の実体（全フィールド）を書き換える。
[assembly: InternalsVisibleTo("Hidano.FacialControl.Editor")]
[assembly: InternalsVisibleTo("Hidano.FacialControl.Tests.EditMode")]
