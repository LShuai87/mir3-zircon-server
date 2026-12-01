using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;

namespace Client.Envir
{
    // Single render thread. A window contains only intervals between successful presents.
    internal sealed class MovementTrace
    {
        private readonly List<long> _intervals = new List<long>();
        private long? _lastPresent;
        private long _windowTicks;
        private int _floorCount, _lightCount, _frameFloorCount, _frameLightCount;
        private long _floorTicks, _lightTicks, _frameFloorTicks, _frameLightTicks;
        private int _shadowChecks, _shadowHits, _trialChecks;
        private long _shadowTicks, _shadowMaxTicks, _shadowBytes;
        private readonly HashSet<string> _trialHits = new HashSet<string>();

        internal void BeginFrame()
        {
            _frameFloorCount = _frameLightCount = 0;
            _frameFloorTicks = _frameLightTicks = 0;
        }

        internal void RecordFloor(long ticks)
        {
            _frameFloorCount++;
            _frameFloorTicks += ticks;
        }

        internal void RecordLight(long ticks)
        {
            _frameLightCount++;
            _frameLightTicks += ticks;
        }

        internal void RecordMapShadow(long ticks, bool trial, string library, int index, long bytes)
        {
            _shadowChecks++;
            _shadowTicks += ticks;
            _shadowMaxTicks = Math.Max(_shadowMaxTicks, ticks);
            if (trial) _trialChecks++;
            if (bytes == 0) return;
            _shadowHits++;
            _shadowBytes += bytes;
            if (trial) _trialHits.Add(System.IO.Path.GetFileNameWithoutExtension(library) + ":" + index.ToString(CultureInfo.InvariantCulture));
        }

        internal string Presented(long timestamp)
        {
            long? previous = _lastPresent;
            _lastPresent = timestamp;
            if (!previous.HasValue) return null;

            long interval = timestamp - previous.Value;
            _intervals.Add(interval);
            _windowTicks += interval;
            _floorCount += _frameFloorCount;
            _floorTicks += _frameFloorTicks;
            _lightCount += _frameLightCount;
            _lightTicks += _frameLightTicks;

            return _windowTicks >= 30 * Stopwatch.Frequency ? Flush() : null;
        }

        internal string Flush()
        {
            // Start with a fresh pair of presents after reporting, so sorting and log I/O
            // do not become a frame-time sample in the next window.
            _lastPresent = null;
            if (_intervals.Count == 0) return null;

            _intervals.Sort();
            double seconds = _windowTicks / (double)Stopwatch.Frequency;
            string report = string.Format(CultureInfo.InvariantCulture,
                "seconds={0:F3} intervals={1} presentP50Ms={2:F3} presentP95Ms={3:F3} presentP99Ms={4:F3} " +
                "floorRebuilds={5} floorRebuildsPerSecond={6:F2} floorMeanCpuMs={7:F3} " +
                "lightRebuilds={8} lightMeanCpuMs={9:F3}",
                seconds, _intervals.Count, Percentile(0.50), Percentile(0.95), Percentile(0.99),
                _floorCount, seconds > 0 ? _floorCount / seconds : 0, MeanMilliseconds(_floorTicks, _floorCount),
                _lightCount, MeanMilliseconds(_lightTicks, _lightCount));

            if (_shadowChecks != 0)
            {
                report += string.Format(CultureInfo.InvariantCulture,
                    " mapShadowChecks={0} mapShadowHits={1} trialChecks={2} shadowCpuMs={3:F3} shadowMaxCpuMs={4:F3} shadowTextureBytesCreated={5} trialHits={6}",
                    _shadowChecks, _shadowHits, _trialChecks, MeanMilliseconds(_shadowTicks, 1),
                    MeanMilliseconds(_shadowMaxTicks, 1), _shadowBytes, string.Join(",", _trialHits));
                _shadowChecks = _shadowHits = _trialChecks = 0;
                _shadowTicks = _shadowMaxTicks = _shadowBytes = 0;
                _trialHits.Clear();
            }
            _intervals.Clear();
            _windowTicks = _floorTicks = _lightTicks = 0;
            _floorCount = _lightCount = 0;
            return report;
        }

        private double Percentile(double fraction)
        {
            int index = (int)Math.Ceiling(fraction * _intervals.Count) - 1;
            return MeanMilliseconds(_intervals[index], 1);
        }

        private static double MeanMilliseconds(long ticks, int count)
        {
            return count == 0 ? 0 : ticks * 1000.0 / Stopwatch.Frequency / count;
        }
    }
}
