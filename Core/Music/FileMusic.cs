using System;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace FancyEngine;

/// <summary>
/// Spielt eine Musikdatei über Media Foundation (mp3, wav, m4a, flac …). Angehalten wird durch Schließen:
/// ein nur pausierter Ausgabestrom hielte den PC vom Standby ab. Läuft nur auf dem Musik-Thread.
/// </summary>
internal sealed class FileMusic : IDisposable
{
    readonly MediaFoundationReader _reader;
    readonly WasapiOut _out;
    readonly Stream _stream;
    volatile bool _stopped;

    public string DeviceId { get; }
    public Exception? Error { get; private set; }
    /// <summary>Titel zu Ende (ohne Wiederholen) oder Ausgabe abgebrochen, z. B. Kopfhörer abgezogen.</summary>
    public bool Ended => _stream.Ended;
    public bool Stopped => _stopped;
    public TimeSpan Position => _reader.CurrentTime;

    public FileMusic(string path, MMDevice device, TimeSpan from, bool loop)
    {
        DeviceId = device.ID;
        // RepositionInRead: gelesen und gespult wird nur auf dem Wiedergabe-Thread
        _reader = new MediaFoundationReader(path, new MediaFoundationReader.MediaFoundationReaderSettings { RequestFloatOutput = true, RepositionInRead = true });
        try
        {
            if (from > TimeSpan.Zero && from < _reader.TotalTime) _reader.CurrentTime = from;
            _stream = new Stream(_reader) { Loop = loop };
            _out = new WasapiOut(device, AudioClientShareMode.Shared, true, 200);
            _out.PlaybackStopped += (_, e) => { Error = e.Exception; _stopped = true; };
            _out.Init(_stream);
        }
        catch
        {
            _out?.Dispose();
            _reader.Dispose();
            throw;
        }
    }

    public void Play() => _out.Play();

    public void Set(float gain, bool loop, int fadeMs)
    {
        _stream.Loop = loop;
        _stream.Fade(gain, fadeMs);
    }

    /// <summary>Blendet aus und wartet darauf (nur auf dem Musik-Thread aufrufen).</summary>
    public void FadeOut(int ms)
    {
        _stream.Fade(0, ms);
        long end = Environment.TickCount64 + ms + 250; // der Puffer läuft etwas nach
        while (!_stopped && !_stream.Silent && Environment.TickCount64 < end) Thread.Sleep(10);
    }

    public void Dispose()
    {
        try { _out.Dispose(); } catch (Exception ex) { Config.Log(ex); }
        try { _reader.Dispose(); } catch (Exception ex) { Config.Log(ex); }
    }

    sealed class Stream : ISampleProvider
    {
        readonly WaveStream _source;
        readonly ISampleProvider _samples;
        readonly GainRamp _ramp = new();
        readonly object _lock = new();
        volatile bool _ended;
        float _target;

        public Stream(WaveStream source)
        {
            _source = source;
            _samples = source.ToSampleProvider();
        }

        public WaveFormat WaveFormat => _samples.WaveFormat;
        public volatile bool Loop;
        public bool Ended => _ended;
        public bool Silent { get { lock (_lock) return _ramp.Settled && _ramp.Value == 0; } }

        public void Fade(float gain, int ms)
        {
            lock (_lock)
            {
                if (gain == _target) return;
                _target = gain;
                _ramp.To(gain, WaveFormat.SampleRate * ms / 1000);
            }
        }

        public int Read(float[] buffer, int offset, int count)
        {
            int got = 0;
            bool rewound = false;
            while (got < count)
            {
                int n = _samples.Read(buffer, offset + got, count - got);
                if (n > 0) { got += n; rewound = false; continue; }
                // Zweimal hintereinander nichts: leere oder defekte Datei, nicht endlos zurückspulen
                if (!Loop || rewound) break;
                _source.Position = 0;
                rewound = true;
            }
            if (got == 0) { _ended = true; return 0; }

            int channels = WaveFormat.Channels;
            lock (_lock)
                for (int i = 0; i + channels <= got; i += channels)
                {
                    float gain = _ramp.Next();
                    for (int c = 0; c < channels; c++) buffer[offset + i + c] *= gain;
                }
            return got;
        }
    }
}
