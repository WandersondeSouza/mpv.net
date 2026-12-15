using System.Globalization;
using System.Runtime.InteropServices;

using static MpvNet.Native.LibMpv;

namespace MpvNet;

public partial class MpvClient
{
    // Copy just the fields consumed by the track menu in a single native read.
    // No node or pointer may outlive mpv_free_node_contents.
    internal sealed class NativeTrack
    {
        internal int Id;
        internal string Type = "", Title = "", Language = "", Codec = "";
        internal string Width = "", Height = "", Fps = "";
        internal bool External, Default, Forced;
        internal int Channels, SampleRate;
    }

    internal List<NativeTrack> ReadTrackList()
    {
        List<NativeTrack> tracks = [];
        if (!TryEnterNativeOperation(out var operation))
            return tracks;

        using (operation)
        {
            if (Handle == 0 || mpv_get_property(Handle, GetUtf8Bytes("track-list"),
                mpv_format.MPV_FORMAT_NODE, out mpv_node node) < 0)
                return tracks;

            try
            {
                if (node.format != mpv_format.MPV_FORMAT_NODE_ARRAY || node.list == 0)
                    return tracks;

                var list = Marshal.PtrToStructure<mpv_node_list>(node.list);
                if (list.values == 0)
                    return tracks;

                for (int i = 0; i < list.num; i++)
                {
                    var entry = Marshal.PtrToStructure<mpv_node>(list.values + checked(i * Marshal.SizeOf<mpv_node>()));
                    if (entry.format != mpv_format.MPV_FORMAT_NODE_MAP || entry.list == 0)
                        continue;

                    var track = ReadTrack(Marshal.PtrToStructure<mpv_node_list>(entry.list));
                    if (track.Id > 0 && track.Type is "video" or "audio" or "sub")
                        tracks.Add(track);
                }
            }
            finally
            {
                mpv_free_node_contents(ref node);
            }
        }
        return tracks;
    }

    static NativeTrack ReadTrack(mpv_node_list map)
    {
        NativeTrack track = new();
        if (map.keys == 0 || map.values == 0)
            return track;

        for (int i = 0; i < map.num; i++)
        {
            string key = ConvertFromUtf8(Marshal.ReadIntPtr(map.keys, checked(i * IntPtr.Size)));
            var value = Marshal.PtrToStructure<mpv_node>(map.values + checked(i * Marshal.SizeOf<mpv_node>()));
            switch (key, value.format)
            {
                case ("id", mpv_format.MPV_FORMAT_INT64) when value.int64 is > 0 and <= int.MaxValue:
                    track.Id = (int)value.int64;
                    break;
                case ("type", mpv_format.MPV_FORMAT_STRING): track.Type = ConvertFromUtf8(value.str); break;
                case ("title", mpv_format.MPV_FORMAT_STRING): track.Title = ConvertFromUtf8(value.str); break;
                case ("lang", mpv_format.MPV_FORMAT_STRING): track.Language = ConvertFromUtf8(value.str); break;
                case ("codec", mpv_format.MPV_FORMAT_STRING): track.Codec = ConvertFromUtf8(value.str); break;
                case ("external", mpv_format.MPV_FORMAT_FLAG): track.External = value.flag != 0; break;
                case ("default", mpv_format.MPV_FORMAT_FLAG): track.Default = value.flag != 0; break;
                case ("forced", mpv_format.MPV_FORMAT_FLAG): track.Forced = value.flag != 0; break;
                case ("demux-w", mpv_format.MPV_FORMAT_INT64): track.Width = value.int64.ToString(CultureInfo.InvariantCulture); break;
                case ("demux-h", mpv_format.MPV_FORMAT_INT64): track.Height = value.int64.ToString(CultureInfo.InvariantCulture); break;
                case ("demux-fps", mpv_format.MPV_FORMAT_DOUBLE): track.Fps = value.dbl.ToString("F6", CultureInfo.InvariantCulture); break;
                case ("audio-channels" or "demux-channel-count", mpv_format.MPV_FORMAT_INT64): track.Channels = (int)value.int64; break;
                case ("demux-samplerate", mpv_format.MPV_FORMAT_INT64): track.SampleRate = (int)value.int64; break;
            }
        }
        return track;
    }
}
