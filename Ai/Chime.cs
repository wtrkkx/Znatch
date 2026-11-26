using System.Media;
using System.Windows;

namespace Znatch.Agents;

// ZntchAI's own soft two-note chime when it needs you (instead of the Windows "asterisk")
public static class Chime
{
    static SoundPlayer? _player;

    public static void Play()
    {
        try
        {
            _player ??= new SoundPlayer(Application.GetResourceStream(new Uri("pack://application:,,,/Assets/sounds/zntch-ask.wav")).Stream);
            _player.Play(); // on its own thread: the question shows at once
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException) { } // no sound is better than a crash
    }
}
