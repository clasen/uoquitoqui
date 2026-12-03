using UnityEngine;

namespace Uoquitoqui.Voice
{
    /// <summary>
    /// Sits on the AudioListener's GameObject, where Unity hands over the final mix: every voice
    /// and every game sound about to be played. That mix is the echo canceller's reference.
    /// </summary>
    [AddComponentMenu("")]
    internal sealed class EchoReferenceTap : MonoBehaviour
    {
        public volatile EchoCanceller Target;

        private void OnAudioFilterRead(float[] data, int channels)
        {
            Target?.WriteRender(data, channels);
        }
    }
}
