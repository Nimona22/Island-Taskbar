using System;

namespace IslandTaskbar.Services
{
    /// <summary>
    /// Pure managed 512-sample Hann-window Radix-2 FFT spectrum analyzer producing 11 log-spaced bands (US-023).
    /// Pre-allocates all working buffers so steady-state audio processing performs zero per-frame allocations.
    /// </summary>
    internal sealed class AudioSpectrumAnalyzer
    {
        internal const int DefaultBandCount = 11;
        internal const int FftSize = 512;
        private const int Log2FftSize = 9;
        private const float MinDb = -62f;
        private const float MaxDb = 0f;
        private const float AttackAlpha = 0.55f;
        private const float ReleaseAlpha = 0.30f;
        private const float SilenceSnapThreshold = 0.005f;
        private const float ChangeEpsilon = 0.002f;

        private readonly int _bandCount;
        private readonly float[] _ring = new float[FftSize];
        private readonly float[] _window = new float[FftSize];
        private readonly float[] _real = new float[FftSize];
        private readonly float[] _imag = new float[FftSize];
        private readonly int[] _bitReverse = new int[FftSize];
        private readonly float[] _cosTable = new float[FftSize / 2];
        private readonly float[] _sinTable = new float[FftSize / 2];
        private readonly float[] _smoothedBands;
        private readonly int[] _binStarts;
        private readonly int[] _binEnds;

        private int _ringPos;
        private int _samplesFilled;
        private int _configuredSampleRate;

        internal AudioSpectrumAnalyzer(int bandCount = DefaultBandCount)
        {
            if (bandCount <= 0) throw new ArgumentOutOfRangeException(nameof(bandCount));
            _bandCount = bandCount;
            _smoothedBands = new float[bandCount];
            _binStarts = new int[bandCount];
            _binEnds = new int[bandCount];

            for (int i = 0; i < FftSize; i++)
            {
                _window[i] = 0.5f * (1f - MathF.Cos(2f * MathF.PI * i / (FftSize - 1)));
                int reversed = 0;
                int value = i;
                for (int bit = 0; bit < Log2FftSize; bit++)
                {
                    reversed = (reversed << 1) | (value & 1);
                    value >>= 1;
                }
                _bitReverse[i] = reversed;
            }

            for (int k = 0; k < FftSize / 2; k++)
            {
                float angle = -2f * MathF.PI * k / FftSize;
                _cosTable[k] = MathF.Cos(angle);
                _sinTable[k] = MathF.Sin(angle);
            }
        }

        internal int BandCount => _bandCount;

        internal bool HasNonZeroLevels
        {
            get
            {
                for (int i = 0; i < _bandCount; i++)
                {
                    if (_smoothedBands[i] > 0f) return true;
                }
                return false;
            }
        }

        internal void CopyBands(Span<float> destination)
        {
            int count = Math.Min(destination.Length, _bandCount);
            _smoothedBands.AsSpan(0, count).CopyTo(destination);
        }

        internal bool ProcessFloat32(ReadOnlySpan<float> interleaved, int channels, int sampleRate)
        {
            if (channels <= 0 || sampleRate <= 0 || interleaved.Length < channels) return false;
            int frames = interleaved.Length / channels;
            float invChannels = 1f / channels;
            for (int f = 0; f < frames; f++)
            {
                float sum = 0f;
                int offset = f * channels;
                for (int c = 0; c < channels; c++)
                {
                    float sample = interleaved[offset + c];
                    if (float.IsFinite(sample)) sum += sample;
                }
                PushSample(sum * invChannels);
            }

            return _samplesFilled >= FftSize && ComputeBands(sampleRate);
        }

        internal bool ProcessPcm16(ReadOnlySpan<short> interleaved, int channels, int sampleRate)
        {
            if (channels <= 0 || sampleRate <= 0 || interleaved.Length < channels) return false;
            int frames = interleaved.Length / channels;
            float scale = 1f / (channels * 32768f);
            for (int f = 0; f < frames; f++)
            {
                int sum = 0;
                int offset = f * channels;
                for (int c = 0; c < channels; c++)
                {
                    sum += interleaved[offset + c];
                }
                PushSample(sum * scale);
            }

            return _samplesFilled >= FftSize && ComputeBands(sampleRate);
        }

        internal bool ProcessSilence(int frames, int sampleRate)
        {
            if (frames <= 0) return StepDecay();
            int zeros = Math.Min(frames, FftSize);
            for (int i = 0; i < zeros; i++)
            {
                PushSample(0f);
            }
            return StepDecay();
        }

        internal bool StepDecay()
        {
            bool changed = false;
            float retain = 1f - ReleaseAlpha;
            for (int b = 0; b < _bandCount; b++)
            {
                float current = _smoothedBands[b];
                if (current <= 0f) continue;
                float next = current * retain;
                if (next < SilenceSnapThreshold) next = 0f;
                if (MathF.Abs(next - current) >= ChangeEpsilon || next == 0f)
                {
                    _smoothedBands[b] = next;
                    changed = true;
                }
            }
            return changed;
        }

        internal void Reset()
        {
            Array.Clear(_ring);
            Array.Clear(_smoothedBands);
            _ringPos = 0;
            _samplesFilled = 0;
        }

        private void PushSample(float sample)
        {
            _ring[_ringPos] = sample;
            _ringPos = (_ringPos + 1) & (FftSize - 1);
            if (_samplesFilled < FftSize) _samplesFilled++;
        }

        private void EnsureBandEdges(int sampleRate)
        {
            if (_configuredSampleRate == sampleRate) return;
            _configuredSampleRate = sampleRate;
            int half = FftSize / 2;
            double binHz = (double)sampleRate / FftSize;
            double fMin = 60.0;
            double fMax = Math.Min(12000.0, sampleRate * 0.45);
            if (fMax <= fMin) fMax = Math.Max(fMin + 100.0, sampleRate * 0.45);
            double ratio = fMax / fMin;

            for (int b = 0; b < _bandCount; b++)
            {
                double lowFreq = fMin * Math.Pow(ratio, (double)b / _bandCount);
                double highFreq = fMin * Math.Pow(ratio, (double)(b + 1) / _bandCount);
                int start = Math.Clamp((int)Math.Floor(lowFreq / binHz), 1, half - 1);
                int end = Math.Clamp((int)Math.Ceiling(highFreq / binHz), start + 1, half);
                _binStarts[b] = start;
                _binEnds[b] = end;
            }
        }

        private bool ComputeBands(int sampleRate)
        {
            EnsureBandEdges(sampleRate);

            for (int i = 0; i < FftSize; i++)
            {
                int src = (_ringPos + i) & (FftSize - 1);
                int dst = _bitReverse[i];
                _real[dst] = _ring[src] * _window[i];
                _imag[dst] = 0f;
            }

            // Iterative Cooley-Tukey Radix-2 FFT.
            for (int size = 2; size <= FftSize; size <<= 1)
            {
                int halfSize = size >> 1;
                int tableStep = FftSize / size;
                for (int i = 0; i < FftSize; i += size)
                {
                    int tableIndex = 0;
                    for (int j = i; j < i + halfSize; j++)
                    {
                        int k = j + halfSize;
                        float cos = _cosTable[tableIndex];
                        float sin = _sinTable[tableIndex];
                        float tr = _real[k] * cos - _imag[k] * sin;
                        float ti = _real[k] * sin + _imag[k] * cos;
                        _real[k] = _real[j] - tr;
                        _imag[k] = _imag[j] - ti;
                        _real[j] += tr;
                        _imag[j] += ti;
                        tableIndex += tableStep;
                    }
                }
            }

            // Single-sided normalization compensated for Hann window coherent gain (0.5).
            const float norm = 4.0f / FftSize;
            bool changed = false;

            for (int b = 0; b < _bandCount; b++)
            {
                int start = _binStarts[b];
                int end = _binEnds[b];
                float peak = 0f;
                for (int bin = start; bin < end; bin++)
                {
                    float re = _real[bin];
                    float im = _imag[bin];
                    float mag = MathF.Sqrt(re * re + im * im) * norm;
                    if (mag > peak) peak = mag;
                }

                float target;
                if (peak <= 1e-6f)
                {
                    target = 0f;
                }
                else
                {
                    float db = 20f * MathF.Log10(peak);
                    target = Math.Clamp((db - MinDb) / (MaxDb - MinDb), 0f, 1f);
                }

                float current = _smoothedBands[b];
                float alpha = target > current ? AttackAlpha : ReleaseAlpha;
                float next = current + (target - current) * alpha;
                if (next < SilenceSnapThreshold && target == 0f) next = 0f;

                if (MathF.Abs(next - current) >= ChangeEpsilon || (next == 0f && current != 0f))
                {
                    _smoothedBands[b] = next;
                    changed = true;
                }
            }

            return changed;
        }
    }
}
