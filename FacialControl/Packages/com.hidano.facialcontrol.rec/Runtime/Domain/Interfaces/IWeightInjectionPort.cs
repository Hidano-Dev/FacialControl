using Hidano.FacialControl.Rec.Domain.Models;

namespace Hidano.FacialControl.Rec.Domain.Interfaces
{
    /// <summary>
    /// Playback output port for layer weight samples.
    /// </summary>
    public interface IWeightInjectionPort : IInjectionPort
    {
        void InjectLayerWeight(string layerName, float weight);
    }
}
