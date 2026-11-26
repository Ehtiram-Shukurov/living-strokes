using UnityEngine;

// Short, quiet interface sounds, made in code so the project needs no audio files.
public static class Sfx
{
    public static bool On = true;

    static AudioSource source;
    static AudioClip pick, drop, start, stop, keep, remove, step;

    public static void Pick() { Play(ref pick, "pick", 880f, 0f); }
    public static void Drop() { Play(ref drop, "drop", 520f, 0f); }
    public static void RecordStart() { Play(ref start, "record start", 660f, 0f); }
    public static void RecordStop() { Play(ref stop, "record stop", 440f, 0f); }
    public static void Keep() { Play(ref keep, "keep", 660f, 990f); }
    public static void Remove() { Play(ref remove, "remove", 330f, 220f); }
    public static void Step() { Play(ref step, "step", 784f, 1175f); }

    // One soft tone, or two in a row when second is not 0.
    static void Play(ref AudioClip clip, string name, float first, float second)
    {
        if (!On || !Application.isPlaying) return;
        if (source == null)
        {
            var go = new GameObject("InterfaceSounds");
            source = go.AddComponent<AudioSource>();
            source.spatialBlend = 0f;
            source.volume = 0.18f;
        }
        if (clip == null)
        {
            const int rate = 44100;
            int note = rate * 7 / 100;
            var data = new float[second > 0f ? note * 2 : note];
            for (int i = 0; i < data.Length; i++)
            {
                int k = i % note;
                float f = i < note ? first : second;
                float envelope = Mathf.Min(1f, k / 200f) * Mathf.Exp(-5f * k / note);
                data[i] = Mathf.Sin(2f * Mathf.PI * f * k / rate) * envelope;
            }
            clip = AudioClip.Create(name, data.Length, 1, rate, false);
            clip.SetData(data, 0);
        }
        source.PlayOneShot(clip);
    }
}
