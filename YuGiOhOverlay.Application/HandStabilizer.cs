using YuGiOhOverlay.Domain;

namespace YuGiOhOverlay.Application;

public sealed class HandStabilizer(RecognitionOptions options)
{
    private sealed record Track(CardDetection Card, int Frames);
    private List<Track> _previous = [];
    private string? _geometry;
    private DateTimeOffset? _lastFrame;
    private int _emptyFrames;

    public void Reset() { _previous = []; _geometry = null; _emptyFrames = 0; _lastFrame = null; }

    public BoardState Observe(CapturedFrame frame, IReadOnlyList<CardDetection> detections)
    {
        // Ambiguous overlapping identities are discarded, never resolved by a forced match.
        var eligible = detections.Where(d => d.CardId is not null && d.Zone.IsValid
            && double.IsFinite(d.Confidence) && d.Confidence >= options.MinimumConfidence && d.Confidence <= 1).ToArray();
        var current = eligible.Where(d => !eligible.Any(other => other.CardId != d.CardId
            && other.Zone.Overlap(d.Zone) >= options.DuplicateOverlap))
            .OrderByDescending(d => d.Confidence).Aggregate(new List<CardDetection>(), (list, detection) =>
            {
                if (!list.Any(d => d.Zone.Overlap(detection.Zone) >= options.DuplicateOverlap)) list.Add(detection);
                return list;
            });
        if (_geometry != frame.GeometryKey || _lastFrame is not { } last || frame.CapturedAt <= last
            || frame.CapturedAt - last > TimeSpan.FromMilliseconds(options.MaximumAgeMilliseconds))
            Reset();

        // Pair each visible copy at most once. A missing copy loses its history
        // immediately, without resetting the other cards.
        var next = new List<Track>(current.Count);
        foreach (var detection in current.OrderBy(d => d.Zone.X))
        {
            var previous = _previous.Where(t => t.Card.CardId == detection.CardId)
                .MaxBy(t => t.Card.Zone.Overlap(detection.Zone));
            int frames = 1;
            if (previous is not null && previous.Card.Zone.Overlap(detection.Zone) >= options.StableZoneOverlap)
            {
                frames = Math.Min(options.StableFrames, previous.Frames + 1);
                _previous.Remove(previous);
            }
            next.Add(new(detection with { IsConfirmed = frames >= options.StableFrames }, frames));
        }
        _emptyFrames = next.Count == 0 ? Math.Min(options.StableFrames, _emptyFrames + 1) : 0;
        _previous = next;
        _geometry = frame.GeometryKey;
        _lastFrame = frame.CapturedAt;
        return new(frame.CapturedAt, next.Select(t => t.Card).ToArray(),
            next.Count == 0 ? _emptyFrames >= options.StableFrames : next.All(t => t.Card.IsConfirmed));
    }
}
