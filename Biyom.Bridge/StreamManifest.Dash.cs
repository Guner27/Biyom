
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Biyom.Bridge;

public static partial class StreamManifest
{
    private sealed class DashDocument
    {
        private readonly Uri address;
        private readonly XElement period;
        private readonly (XElement Set, XElement Representation)[] representations;
        private readonly double seconds;

        internal DashDocument(Uri address, string text)
        {
            this.address = address;
            using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = ManifestLimit
            });
            XElement mpd;
            try { mpd = XElement.Load(reader); }
            catch (XmlException) { throw new InvalidDataException("DASH yayın listesi okunamadı."); }
            if (mpd.Name.LocalName != "MPD") throw new NotSupportedException("Geçerli DASH listesi bulunamadı.");
            if (Attr(mpd, "type") is not (null or "static"))
                throw new InvalidDataException("Canlı yayınlar bu indirme yöntemiyle desteklenmiyor.");
            var periods = Elements(mpd, "Period").Take(2).ToArray();
            if (periods.Length != 1) throw new NotSupportedException("Bu DASH yayınında birden fazla dönem var.");
            period = periods[0];
            if (mpd.Descendants().Any(node => node.Name.LocalName == "ContentProtection"))
                throw new InvalidDataException("Şifreli yayınlar yerel indirmede desteklenmiyor.");
            seconds = Attr(period, "duration") is { } duration ? Duration(duration) :
                Duration(Attr(mpd, "mediaPresentationDuration")) - Duration(Attr(period, "start"));
            representations = Elements(period, "AdaptationSet")
                .SelectMany(set => Elements(set, "Representation").Select(rep => (set, rep))).ToArray();
            if (representations.Length > 256 || representations.Select(row => Attr(row.Representation, "id"))
                .Where(id => id is not null).GroupBy(id => id).Any(group => group.Count() > 1))
                throw new NotSupportedException("DASH parça kimlikleri yerel olarak çözülemedi.");
        }

        internal Choice[] Choices()
        {
            var audio = representations.Where(row => Type(row) == "audio" && Supported(row.Representation))
                .GroupBy(row => Attr(row.Set, "lang") ?? "").Take(6)
                .Select(group => group.MaxBy(row => Integer(Attr(row.Representation, "bandwidth")))).ToArray();
            if (audio.Length == 0 && representations.Any(row => Type(row) == "audio"))
                throw new NotSupportedException("DASH ses parçaları yerel olarak çözülemedi.");
            var result = new List<Choice>();
            foreach (var row in representations.Where(row => Type(row) == "video" && Supported(row.Representation)))
            {
                int height = (int)Integer(Value(row, "height"), 8640);
                string video = Attr(row.Representation, "id")!;
                string codec = SafeLabel(Value(row, "codecs") ?? "");
                double fps = FrameRate(Value(row, "frameRate"));
                if (audio.Length == 0) result.Add(new(height, fps, codec, "", true, false, VideoId:video));
                foreach (var sound in audio)
                    result.Add(new(height, fps, codec, SafeLabel(Attr(sound.Set, "lang") ?? ""), true, true,
                        VideoId:video, AudioId:Attr(sound.Representation, "id")!));
            }
            if (result.Count == 0) throw new NotSupportedException("DASH listesinde yerel olarak indirilebilir bir görüntü bulunamadı.");
            return result.ToArray();
        }

        internal bool CanPlan(Choice choice)
        {
            try { _ = Plan(choice); return true; }
            catch (NotSupportedException) { return false; }
        }

        internal StreamPlan Plan(Choice choice, MediaSelection? selection = null, bool standalone = false)
        {
            var video = ReadTrack(choice.VideoId);
            if (selection is not null) return SelectedPlan(choice, video, selection, standalone);
            return choice.AudioId.Length == 0
                ? new([new("Görüntü", video, false)], false, seconds)
                : new([new("Görüntü", video, false), new("Ses", ReadTrack(choice.AudioId), false)], true, seconds);
        }

        private StreamPiece[] ReadTrack(string id)
        {
            var (set, rep) = representations.Single(row => Attr(row.Representation, "id") == id);
            XElement[] levels = [period.Parent!, period, set, rep];
            var uri = MediaAddress(levels);
            var addressing = Addressing(rep);
            if (addressing is null) throw new NotSupportedException("DASH parça adresleri çözülemedi.");
            if (addressing == "SegmentList")
            {
                var lists = levels.Select(level => Element(level, "SegmentList")).OfType<XElement>().Reverse().ToArray();
                var initialization = lists.Select(list => Element(list, "Initialization")).OfType<XElement>().FirstOrDefault();
                var urls = lists.Select(list => Elements(list, "SegmentURL").Take(PieceLimit + 1).ToArray()).FirstOrDefault(urls => urls.Length > 0);
                if (initialization is null || urls is null || urls.Length > PieceLimit)
                    throw new NotSupportedException("DASH parça listesi eksik veya beklenenden uzun.");
                return [RangePiece(Link(uri, Attr(initialization, "sourceURL") ?? ""), Attr(initialization, "range")) with { Initialization = true },
                    ..urls.Select(url => RangePiece(Link(uri, Attr(url, "media") ?? ""), Attr(url, "mediaRange")))];
            }

            var templates = levels.Select(level => Element(level, "SegmentTemplate")).OfType<XElement>().Reverse().ToArray();
            string? Template(string name) => templates.Select(template => Attr(template, name)).FirstOrDefault(value => value is not null);
            string start = Template("initialization") ?? throw new NotSupportedException("DASH başlangıç parçası bulunamadı.");
            string media = Template("media") ?? throw new NotSupportedException("DASH parça adres şablonu bulunamadı.");
            string bandwidth = Attr(rep, "bandwidth") ?? "0";
            long number = Integer(Template("startNumber"), int.MaxValue, 1);
            long scale = Integer(Template("timescale"), int.MaxValue, 1);
            if (scale == 0) throw new InvalidDataException("DASH zaman ölçeği geçersiz.");
            long presentationOffset = Integer(Template("presentationTimeOffset"), long.MaxValue);
            if (presentationOffset != 0)
                throw new NotSupportedException("Bu DASH zaman kaydırması yerel indirmede desteklenmiyor.");
            var times = templates.Select(template => Element(template, "SegmentTimeline")).OfType<XElement>().FirstOrDefault();
            var result = new List<StreamPiece> { new(Link(uri, Expand(start, id, bandwidth, number, 0)), Initialization: true) };
            if (times is not null)
            {
                var entries = Elements(times, "S").Take(PieceLimit + 1).ToArray();
                long time = 0;
                for (int index = 0; index < entries.Length; index++)
                {
                    var entry = entries[index];
                    time = Integer(Attr(entry, "t"), long.MaxValue, time);
                    long duration = Integer(Attr(entry, "d"), int.MaxValue);
                    if (duration == 0) throw new InvalidDataException("DASH parça süresi geçersiz.");
                    string? repeatValue = Attr(entry, "r");
                    long repeat = repeatValue == "-1"
                        ? (long)Math.Ceiling(((index + 1 < entries.Length
                            ? Integer(Attr(entries[index + 1], "t"), long.MaxValue) : seconds * scale) - time) / duration) - 1
                        : Integer(repeatValue, PieceLimit);
                    if (repeat < 0 || repeat >= PieceLimit)
                        throw new NotSupportedException("DASH tekrar sayısı belirlenemedi.");
                    for (int part = 0; part <= repeat; part++) { Add(time); time = checked(time + duration); }
                }
            }
            else
            {
                long duration = Integer(Template("duration"), int.MaxValue);
                if (seconds <= 0 || duration <= 0) throw new NotSupportedException("DASH parça süresi belirlenemedi.");
                double count = Math.Ceiling(seconds * scale / duration);
                if (count > PieceLimit) throw new NotSupportedException("DASH listesi çok fazla parça içeriyor.");
                for (int index = 0; index < count; index++) Add(index * duration);
            }
            if (result.Count <= 1) throw new InvalidDataException("DASH listesinde medya parçaları yok.");
            return result.ToArray();

            void Add(long time)
            {
                if (result.Count > PieceLimit) throw new NotSupportedException("DASH listesi çok fazla parça içeriyor.");
                result.Add(new(Link(uri, Expand(media, id, bandwidth, number++, time))));
            }
        }

        private Uri MediaAddress(IEnumerable<XElement> levels)
        {
            var uri = address;
            foreach (var level in levels)
                if (Element(level, "BaseURL") is { } node && node.Value.Trim() is { Length: > 0 } resolved)
                    uri = Link(uri, resolved);
            return uri;
        }

        private sealed record DashRendition(MediaTrackOption Option, string Representation, string Format, Uri? File = null);

        internal (MediaTrackGroup? Group, string DefaultAudio) ExtraOptions(Choice choice)
        {
            var (sounds, captions) = ExtraRenditions();
            var embedded = CaptionDescriptors(choice);
            if (sounds.Length == 0 && captions.Length == 0 && embedded.Length == 0) return (null, "");
            string group = embedded.Length == 0 ? "dash" : MediaSelection.Key("dash-cea", string.Join(',', embedded.Select(track => track.Option.Id)));
            return (new(group, sounds.Select(track => track.Option).ToArray(), [..captions.Select(track => track.Option), ..embedded.Select(track => track.Option)]),
                sounds.FirstOrDefault(track => track.Representation == choice.AudioId)?.Option.Id ?? "");
        }

        private (DashRendition[] Audio, DashRendition[] Subtitles) ExtraRenditions()
        {
            var audio = representations.Where(row => Type(row) == "audio" && Supported(row.Representation))
                .GroupBy(row => row.Set).Take(12).Select(group => group.MaxBy(row => Integer(Attr(row.Representation, "bandwidth"))))
                .Select(row => Describe(row, "audio", "")).Where(row => row is not null).OfType<DashRendition>().ToArray();
            var subtitles = representations.GroupBy(row => row.Set).Take(256)
                .Select(group => group.Select(row =>
                {
                    string? mime = Value(row, "mimeType");
                    string codec = Value(row, "codecs") ?? "";
                    string format = mime switch
                    {
                        "text/vtt" => "vtt",
                        "application/x-subrip" or "text/srt" => "srt",
                        "application/ttml+xml" => "ttml",
                        "application/mp4" when codec.StartsWith("tx3g") => "tx3g",
                        _ => ""
                    };
                    return format == "" ? null : Describe(row, "subtitle", format);
                }).FirstOrDefault(track => track is not null)).OfType<DashRendition>().Take(24).ToArray();
            return (audio, subtitles);
        }

        private DashRendition? Describe((XElement Set, XElement Representation) row, string kind, string format)
        {
            var (set, rep) = row;
            string id = Attr(rep, "id") ?? "";
            Uri? direct = null;
            if (format is "vtt" or "srt" or "ttml")
            {
                if (Addressing(rep) is not null || Element(rep, "BaseURL") is null && Element(set, "BaseURL") is null)
                    return null;
                direct = MediaAddress([period.Parent!, period, set, rep]);
            }
            else if (!Supported(rep)) return null;
            string language = SafeLabel(Value(row, "lang") ?? "");
            string name = SafeLabel(Element(set, "Label")?.Value ?? (language.Length > 0 ? language : kind == "audio" ? "Ses" : "Altyazı"));
            var option = new MediaTrackOption(MediaSelection.Key("dash", kind, id, language, direct?.AbsoluteUri), name, language);
            return new(option, id, format, direct);
        }

        private EmbeddedCaption[] CaptionDescriptors(Choice choice)
        {
            var (set, representation) = representations.Single(row => Attr(row.Representation, "id") == choice.VideoId);
            var descriptors = Elements(set, "Accessibility").Concat(Elements(representation, "Accessibility"));
            var captions = new List<EmbeddedCaption>();
            foreach (var descriptor in descriptors)
            {
                string? scheme = Attr(descriptor, "schemeIdUri");
                if (scheme is not ("urn:scte:dash:cc:cea-608:2015" or "urn:scte:dash:cc:cea-708:2015")) continue;
                bool modern = scheme == "urn:scte:dash:cc:cea-708:2015";
                string value = Attr(descriptor, "value") ?? "";
                foreach (Match match in Regex.Matches(value, modern
                    ? @"(?:^|[;,])\s*(?<channel>[0-9]{1,2})=lang:(?<lang>[A-Za-z]{3})(?=\s*[,;]|$)"
                    : @"(?:^|;)\s*(?<channel>CC[1-4])=(?<lang>[A-Za-z]{3})(?=\s*;|$)"))
                {
                    string service = (modern ? "SERVICE" : "") + match.Groups["channel"].Value;
                    if (ValidCaptionService(service))
                        captions.Add(CreateCaption("dash:" + match.Groups["lang"].Value, service, match.Groups["lang"].Value, ""));
                }
            }
            return captions.DistinctBy(track => track.Option.Id).Take(24).ToArray();
        }

        private StreamPlan SelectedPlan(Choice choice, StreamPiece[] video, MediaSelection selection, bool standalone)
        {
            var embedded = SelectedCaption(CaptionDescriptors(choice), selection, standalone);
            if (embedded is not null) return EmbeddedPlan(embedded, video, false, seconds);
            var (sounds, captions) = ExtraRenditions();
            var audio = Find(selection.Audio, sounds);
            if (!standalone && audio.Length == 0 && choice.AudioId != "")
                audio = [sounds.FirstOrDefault(track => track.Representation == choice.AudioId) ??
                    new(new("", "Ses", choice.Language), choice.AudioId, "")];
            var selected = new List<StreamTrack> { new("Görüntü", video, false, "video") };
            selected.AddRange(audio.Select(track => Load(track, "audio")));
            selected.AddRange(Find(selection.Subtitles, captions).Select(track => Load(track, "subtitle")));
            return new(selected.ToArray(), audio.Length > 0, seconds);

            StreamTrack Load(DashRendition track, string kind) => new(track.Option.Label,
                track.File is not null ? [new(track.File)] : ReadTrack(track.Representation), false, kind,
                track.Option.Language, track.Option.Label, track.Format);

            static DashRendition[] Find(string[] ids, DashRendition[] available) => ids.Select(id =>
                available.FirstOrDefault(track => track.Option.Id == id) ??
                    throw new InvalidDataException("Seçilen DASH ses veya altyazı parçası artık kaynakta yok.")).ToArray();
        }

        private static StreamPiece RangePiece(Uri uri, string? value)
        {
            if (value is null) return new(uri);
            string[] range = value.Split('-');
            if (range.Length != 2 || !long.TryParse(range[0], out long first) ||
                !long.TryParse(range[1], out long last) || first < 0 || last < first || last == long.MaxValue)
                throw new InvalidDataException("DASH bayt aralığı geçersiz.");
            return new(uri, first, last - first + 1);
        }

        private static string Expand(string template, string id, string bandwidth, long number, long time)
        {
            var expanded = Regex.Replace(template, @"\$\$|\$(RepresentationID|Bandwidth|Number|Time)(?:%0([1-9]|1[0-6])d)?\$|\$", match =>
            {
                string value = match.Groups[1].Value switch
                {
                    "RepresentationID" => id, "Bandwidth" => bandwidth,
                    "Number" => number.ToString(Invariant), "Time" => time.ToString(Invariant),
                    _ when match.Value == "$$" => "$",
                    _ => throw new NotSupportedException("DASH parça adres şablonu desteklenmiyor.")
                };
                return match.Groups[2].Success ? value.PadLeft(int.Parse(match.Groups[2].Value, Invariant), '0') : value;
            });
            return expanded;
        }

        private static string? Addressing(XElement rep) => rep.AncestorsAndSelf()
            .TakeWhile(level => level.Name.LocalName != "MPD")
            .Select(level => level.Elements().FirstOrDefault(node => node.Name.LocalName is "SegmentList" or "SegmentTemplate" or "SegmentBase")?.Name.LocalName)
            .FirstOrDefault(name => name is not null);

        private static bool Supported(XElement rep) => Attr(rep, "id") is { Length: > 0 and <= 100 } &&
            Addressing(rep) is "SegmentTemplate" or "SegmentList";
        private static string? Type((XElement Set, XElement Representation) row) => Value(row, "mimeType") switch
        {
            "video/mp4" => "video",
            "audio/mp4" => "audio",
            null when Value(row, "contentType") == "video" && Mp4Video(Value(row, "codecs") ?? "") => "video",
            null when Value(row, "contentType") == "audio" && (Value(row, "codecs") ?? "").StartsWith("mp4a") => "audio",
            _ => null
        };
        private static string? Value((XElement Set, XElement Representation) row, string name) =>
            Attr(row.Representation, name) ?? Attr(row.Set, name);
        private static string? Attr(XElement node, string name) => (string?)node.Attribute(name);
        private static IEnumerable<XElement> Elements(XElement node, string name) => node.Elements(node.Name.Namespace + name);
        private static XElement? Element(XElement node, string name) => node.Element(node.Name.Namespace + name);
        private static long Integer(string? value, long max = int.MaxValue, long fallback = 0) => value is null ? fallback :
            long.TryParse(value, System.Globalization.NumberStyles.None, Invariant, out long parsed) && parsed <= max ? parsed :
                throw new InvalidDataException("DASH sayısal alanı geçersiz.");
        private static double Duration(string? value)
        {
            if (value is null) return 0;
            try { return XmlConvert.ToTimeSpan(value).TotalSeconds; }
            catch (FormatException) { throw new InvalidDataException("DASH yayın süresi geçersiz."); }
        }
    }
}
