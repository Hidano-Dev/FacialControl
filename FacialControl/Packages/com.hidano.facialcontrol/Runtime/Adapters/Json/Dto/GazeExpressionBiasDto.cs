namespace Hidano.FacialControl.Adapters.Json.Dto
{
    /// <summary>profile.json の gaze.channels[].expressionBiases[] エントリ (目線バイアス。HID-532)。</summary>
    [System.Serializable]
    public sealed class GazeExpressionBiasDto
    {
        public string expressionId;
        public float amount;
    }
}
