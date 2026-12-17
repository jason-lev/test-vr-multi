using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

/// <summary>
/// Listens for Xsens MVN joint-angle datagrams on a UDP port and exposes the
/// most recent frame per character (actor) ID.
///
/// Setup: MVN -> Options -> Network Streamer -> add a destination pointing at
/// 127.0.0.1:listenPort with ONLY the joint-angle datagram enabled.
/// </summary>
public class MvnJointAngleReader : MonoBehaviour
{
    // ------------------------------------------------------------------
    // Inspector
    // ------------------------------------------------------------------

    [Header("Network")]
    public int listenPort = 9764;

    [Tooltip("Expected bytes per joint item. 20 = two 4-byte point IDs + three floats.")]
    public int itemStride = 20;

    [Header("Filtering")]
    [Tooltip("-1 accepts all characters. Otherwise only this character ID.")]
    public int onlyCharacterId = -1;

    [Tooltip("Seconds without a packet before a character counts as dropped.")]
    public float characterTimeout = 0.5f;

    [Tooltip("Remove characters from the dictionary once they time out.")]
    public bool pruneStaleCharacters = false;

    [Header("Output")]
    public bool logToConsole = true;

    [Tooltip("Seconds between console dumps. 0 logs every frame and will flood.")]
    public float logInterval = 0.5f;

    [Tooltip("Draw a compact live readout in the Game view.")]
    public bool showOnScreenOverlay = false;

    [Header("Diagnostics (read-only at runtime)")]
    [SerializeField] int _activeCharacterCount;
    [SerializeField] long _packetsReceived;
    [SerializeField] long _packetsParsed;
    [SerializeField] long _packetsRejected;
    [SerializeField] long _packetsDropped;   // discarded by backpressure

    // ------------------------------------------------------------------
    // Data types
    // ------------------------------------------------------------------

    public struct JointAngle
    {
        /// <summary>Point ID: segmentID * 256 + pointID.</summary>
        public int parentPoint;
        public int childPoint;

        /// <summary>Rotation in degrees (MVN uses a ZXY sequence).</summary>
        public float x, y, z;

        public int ParentSegment => parentPoint >> 8;
        public int ChildSegment  => childPoint  >> 8;
    }

    public struct Header
    {
        public string id;              // e.g. "MXTP20"
        public uint   sampleCounter;
        public byte   datagramCounter; // high bit set = last datagram in sample
        public byte   itemCount;
        public uint   timecodeMs;
        public byte   characterId;

        public bool IsLastDatagramInSample => (datagramCounter & 0x80) != 0;
        public int  DatagramIndex          => datagramCounter & 0x7F;
    }

    public class CharacterFrame
    {
        public byte  characterId;
        public uint  sampleCounter;
        public uint  timecodeMs;
        public JointAngle[] joints = Array.Empty<JointAngle>();
        public string formatted = "";
        public float lastSeenTime;
        public long  frameCount;
    }

    // ------------------------------------------------------------------
    // State
    // ------------------------------------------------------------------

    const int HeaderSize = 24;
    const int MaxQueuedPackets = 32;

    UdpClient _client;
    Thread _thread;
    volatile bool _running;
    readonly ConcurrentQueue<byte[]> _queue = new ConcurrentQueue<byte[]>();
    readonly Dictionary<byte, CharacterFrame> _characters = new Dictionary<byte, CharacterFrame>();
    readonly List<byte> _staleScratch = new List<byte>();
    float _nextLog;

    /// <summary>Most recent frame per character ID.</summary>
    public IReadOnlyDictionary<byte, CharacterFrame> Characters => _characters;

    // ------------------------------------------------------------------
    // Lifecycle
    // ------------------------------------------------------------------

    void OnEnable()
    {
        try
        {
            _client = new UdpClient();
            _client.Client.SetSocketOption(
                SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _client.Client.ReceiveBufferSize = 1 << 20;
            _client.Client.Bind(new IPEndPoint(IPAddress.Any, listenPort));
        }
        catch (SocketException e)
        {
            Debug.LogError($"[MVN] Could not bind UDP {listenPort}: {e.Message}");
            _client?.Close();
            _client = null;
            enabled = false;
            return;
        }

        _running = true;
        _thread = new Thread(ReceiveLoop) { IsBackground = true, Name = "MvnJointAngleReader" };
        _thread.Start();

        Debug.Log($"[MVN] Listening for joint angles on UDP {listenPort}");
    }

    void OnDisable()
    {
        _running = false;

        _client?.Close();          // unblocks the pending Receive()
        _client = null;

        if (_thread != null && _thread.IsAlive) _thread.Join(200);
        _thread = null;

        while (_queue.TryDequeue(out _)) { }
        _characters.Clear();
        _activeCharacterCount = 0;
    }

    // ------------------------------------------------------------------
    // Receive thread
    // ------------------------------------------------------------------

    void ReceiveLoop()
    {
        var any = new IPEndPoint(IPAddress.Any, 0);

        while (_running)
        {
            try
            {
                byte[] data = _client.Receive(ref any);
                Interlocked.Increment(ref _packetsReceived);

                // Backpressure: if the main thread stalls, shed oldest packets.
                while (_queue.Count >= MaxQueuedPackets)
                {
                    if (_queue.TryDequeue(out _)) Interlocked.Increment(ref _packetsDropped);
                    else break;
                }

                _queue.Enqueue(data);
            }
            catch (ObjectDisposedException) { break; }
            catch (SocketException)         { if (!_running) break; }
            catch (Exception e)
            {
                Debug.LogWarning($"[MVN] Receive error: {e.Message}");
            }
        }
    }

    // ------------------------------------------------------------------
    // Main thread
    // ------------------------------------------------------------------

    void Update()
    {
        // Process every queued packet — with N characters there are N datagrams
        // per sample, so taking only the newest would starve all but one actor.
        while (_queue.TryDequeue(out var packet))
        {
            if (!TryParse(packet, out var header, out var joints))
            {
                _packetsRejected++;
                continue;
            }

            _packetsParsed++;

            if (onlyCharacterId >= 0 && header.characterId != onlyCharacterId)
                continue;

            if (!_characters.TryGetValue(header.characterId, out var frame))
            {
                frame = new CharacterFrame { characterId = header.characterId };
                _characters[header.characterId] = frame;
                Debug.Log($"[MVN] New character detected: ID {header.characterId} " +
                          $"({joints.Length} joints, datagram {header.id})");
            }

            // UDP can deliver out of order; ignore anything older than what we have.
            // if (frame.frameCount > 0 && header.sampleCounter < frame.sampleCounter)
            //     continue;

            frame.sampleCounter = header.sampleCounter;
            frame.timecodeMs    = header.timecodeMs;
            frame.joints        = joints;
            frame.formatted     = Format(header, joints);
            frame.lastSeenTime  = Time.time;
            frame.frameCount++;
        }

        if (pruneStaleCharacters) PruneStale();

        _activeCharacterCount = CountLive();

        if (logToConsole && Time.time >= _nextLog)
        {
            _nextLog = Time.time + Mathf.Max(0f, logInterval);
            foreach (var kv in _characters)
                Debug.Log(kv.Value.formatted);
        }
    }

    void PruneStale()
    {
        _staleScratch.Clear();
        foreach (var kv in _characters)
            if (Time.time - kv.Value.lastSeenTime > characterTimeout)
                _staleScratch.Add(kv.Key);

        foreach (var id in _staleScratch)
        {
            _characters.Remove(id);
            Debug.Log($"[MVN] Character {id} dropped (no packets for {characterTimeout}s)");
        }
    }

    int CountLive()
    {
        int n = 0;
        foreach (var kv in _characters)
            if (Time.time - kv.Value.lastSeenTime <= characterTimeout) n++;
        return n;
    }

    // ------------------------------------------------------------------
    // Public accessors
    // ------------------------------------------------------------------

    public JointAngle[] GetJoints(byte characterId) =>
        _characters.TryGetValue(characterId, out var f) ? f.joints : Array.Empty<JointAngle>();

    public CharacterFrame GetFrame(byte characterId) =>
        _characters.TryGetValue(characterId, out var f) ? f : null;

    public string GetFormatted(byte characterId) =>
        _characters.TryGetValue(characterId, out var f) ? f.formatted : "";

    public bool IsLive(byte characterId) =>
        _characters.TryGetValue(characterId, out var f) &&
        Time.time - f.lastSeenTime <= characterTimeout;

    public bool TryGetJoint(byte characterId, int index, out JointAngle joint)
    {
        joint = default;
        if (!_characters.TryGetValue(characterId, out var f)) return false;
        if (index < 0 || index >= f.joints.Length) return false;
        joint = f.joints[index];
        return true;
    }

    // ------------------------------------------------------------------
    // Parsing
    // ------------------------------------------------------------------

    bool TryParse(byte[] b, out Header h, out JointAngle[] joints)
    {
        h = default;
        joints = Array.Empty<JointAngle>();

        if (b == null || b.Length < HeaderSize) return false;

        h.id              = Encoding.ASCII.GetString(b, 0, 6);
        h.sampleCounter   = (uint)ReadInt32BE(b, 6);
        h.datagramCounter = b[10];
        h.itemCount       = b[11];
        h.timecodeMs      = (uint)ReadInt32BE(b, 12);
        h.characterId     = b[16];
        // bytes 17-23: body segment count, prop count, finger segment count,
        // reserved, payload size. Not needed for a fixed-stride joint array.

        int stride = Mathf.Max(1, itemStride);
        int payload = b.Length - HeaderSize;

        if (payload <= 0 || payload % stride != 0) return false;

        int n = payload / stride;
        joints = new JointAngle[n];

        for (int i = 0; i < n; i++)
        {
            int o = HeaderSize + i * stride;
            joints[i] = new JointAngle
            {
                parentPoint = ReadInt32BE(b, o),
                childPoint  = ReadInt32BE(b, o + 4),
                x = ReadFloatBE(b, o + 8),
                y = ReadFloatBE(b, o + 12),
                z = ReadFloatBE(b, o + 16),
            };
        }

        return true;
    }

    static int ReadInt32BE(byte[] b, int o) =>
        (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3];

    static float ReadFloatBE(byte[] b, int o)
    {
#if NETSTANDARD2_1_OR_GREATER || UNITY_2021_2_OR_NEWER
        return BitConverter.Int32BitsToSingle(ReadInt32BE(b, o));
#else
        // Fallback for older scripting runtimes.
        var tmp = new byte[4];
        tmp[0] = b[o + 3]; tmp[1] = b[o + 2]; tmp[2] = b[o + 1]; tmp[3] = b[o];
        return BitConverter.ToSingle(tmp, 0);
#endif
    }

    // ------------------------------------------------------------------
    // Formatting
    // ------------------------------------------------------------------

    static readonly StringBuilder _sb = new StringBuilder(2048);

    static string Format(Header h, JointAngle[] joints)
    {
        _sb.Clear();
        _sb.Append($"[MVN] {h.id}  char={h.characterId}  sample={h.sampleCounter}  ")
           .Append($"tc={h.timecodeMs}ms  items={h.itemCount} (parsed {joints.Length})")
           .Append(h.IsLastDatagramInSample ? "  [last]" : $"  [dg {h.DatagramIndex}]")
           .Append('\n');

        for (int i = 0; i < joints.Length; i++)
        {
            var j = joints[i];
            _sb.AppendFormat("  {0,2}  {1,-20} X:{2,8:F2}  Y:{3,8:F2}  Z:{4,8:F2}\n",
                i, JointName(i), j.x, j.y, j.z);
        }

        return _sb.ToString();
    }

    /// Default MVN joint order. VERIFY against your protocol PDF.
    static readonly string[] kJointNames = {
        "jL5S1", "jL4L3", "jL1T12", "jT9T8", "jT1C7", "jC1Head",
        "jRightT4Shoulder", "jRightShoulder", "jRightElbow", "jRightWrist",
        "jLeftT4Shoulder", "jLeftShoulder", "jLeftElbow", "jLeftWrist",
        "jRightHip", "jRightKnee", "jRightAnkle", "jRightBallFoot",
        "jLeftHip", "jLeftKnee", "jLeftAnkle", "jLeftBallFoot",
    };

    static string JointName(int i) =>
        (i >= 0 && i < kJointNames.Length) ? kJointNames[i] : $"joint{i}";

    // ------------------------------------------------------------------
    // Optional on-screen readout
    // ------------------------------------------------------------------

    void OnGUI()
    {
        if (!showOnScreenOverlay) return;

        const int w = 360;
        int h = 60 + _characters.Count * 18;
        GUILayout.BeginArea(new Rect(10, 10, w, h), GUI.skin.box);

        GUILayout.Label($"MVN :{listenPort}   rx {_packetsReceived}   " +
                        $"ok {_packetsParsed}   bad {_packetsRejected}   " +
                        $"shed {_packetsDropped}");

        if (_characters.Count == 0)
        {
            GUILayout.Label("No characters seen yet.");
        }
        else
        {
            foreach (var kv in _characters)
            {
                var f = kv.Value;
                bool live = Time.time - f.lastSeenTime <= characterTimeout;
                GUILayout.Label($"{(live ? "●" : "○")} char {f.characterId}   " +
                                $"{f.joints.Length} joints   sample {f.sampleCounter}");
            }
        }

        GUILayout.EndArea();
    }
}