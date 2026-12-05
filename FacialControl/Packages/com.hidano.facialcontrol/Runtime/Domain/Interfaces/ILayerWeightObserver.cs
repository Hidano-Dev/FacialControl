namespace Hidano.FacialControl.Domain.Interfaces
{
    /// <summary>Observes effective layer weight changes.</summary>
    public interface ILayerWeightObserver
    {
        void OnLayerWeightSample(string layerName, float weight);
    }
}
