using System;
using System.Collections.Generic;
using System.Linq;
using BenchmarkDotNet.Attributes;
using IslandTaskbar.Models;
using IslandTaskbar.Services;

namespace IslandTaskbar.PerformanceBenchmarks
{
    /// <summary>
    /// Deterministic micro-benchmarks for pure-logic services. No UI, Win32, or desktop
    /// session is required, so these run on hosted CI and compare against a committed baseline.
    /// </summary>
    [MemoryDiagnoser]
    [SimpleJob(warmupCount: 3, iterationCount: 5)]
    public class PureLogicBenchmarks
    {
        private readonly float[] _audioBuffer = new float[1024];
        private readonly short[] _pcmBuffer = new short[1024];
        private readonly List<(string InstanceName, double Value)> _gpuSamples = new();
        private readonly double[] _measuredHeights = { 44.0, 48.0, 52.0, 46.0, 50.0 };
        private AudioSpectrumAnalyzer _analyzer = null!;

        [GlobalSetup]
        public void Setup()
        {
            var rng = new Random(12345);
            for (int i = 0; i < _audioBuffer.Length; i++)
            {
                _audioBuffer[i] = (float)(Math.Sin(i * 0.05) * 0.5);
                _pcmBuffer[i] = (short)(Math.Sin(i * 0.05) * 16000);
            }

            for (int i = 0; i < 16; i++)
                _gpuSamples.Add(($"luid_0x00000000_0x0000{i:D4}_phys_0_eng_0_engtype_3D", 12.5 + (i % 4)));

            _analyzer = new AudioSpectrumAnalyzer();
            for (int i = 0; i < AudioSpectrumAnalyzer.FftSize; i++)
                _analyzer.ProcessFloat32(new ReadOnlySpan<float>(_audioBuffer, 0, 1), 1, 48000);
        }

        [Benchmark]
        public double ComputeCpuPercent()
        {
            return SystemActivityCalculator.ComputeCpuPercent(100, 200, 300, 150, 260, 390) ?? 0.0;
        }

        [Benchmark]
        public double? AggregateGpuUtilization()
        {
            return SystemActivityCalculator.AggregateGpuUtilization(_gpuSamples);
        }

        [Benchmark]
        public (double? Down, double? Up) ComputeTransferRates()
        {
            return SystemActivityCalculator.ComputeTransferRates(1_000_000, 500_000, 2_500_000, 900_000, 1.0);
        }

        [Benchmark]
        public double BuildSnapshot()
        {
            var prev = new SystemActivitySample(
                DateTimeOffset.UnixEpoch, true, 100, 200, 300, true, 50, 16_000_000_000, 8_000_000_000,
                true, 1_000_000, 500_000, 2, 25.0);
            var curr = new SystemActivitySample(
                DateTimeOffset.UnixEpoch.AddSeconds(1), true, 150, 260, 390, true, 55, 16_000_000_000, 8_800_000_000,
                true, 2_500_000, 900_000, 2, 30.0);
            return SystemActivityCalculator.BuildSnapshot(prev, curr).CpuPercent ?? 0.0;
        }

        [Benchmark]
        public string FormatThroughput()
        {
            return SystemActivityCalculator.FormatThroughput(1_234_567.0);
        }

        [Benchmark]
        public bool ProcessAudioFrame()
        {
            return _analyzer.ProcessFloat32(_audioBuffer.AsSpan(), 2, 48000);
        }

        [Benchmark]
        public bool ProcessPcm16Frame()
        {
            return _analyzer.ProcessPcm16(_pcmBuffer.AsSpan(), 2, 48000);
        }

        [Benchmark]
        public (double Pins, double Windows) GetViewportHeights()
        {
            return TaskbarRowSizing.GetViewportHeights(120, 90, 40, 40, 180);
        }

        [Benchmark]
        public double GetRowHeight()
        {
            return TaskbarRowSizing.GetRowHeight(_measuredHeights, 40);
        }
    }
}
