using System;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.ArduPilot.Mavlink;

namespace MissionPlanner.ArduPilot.Tests
{
    /// <summary>
    /// The GStreamer pipeline a camera's video stream announcement turns into. The uri comes from the vehicle, so it
    /// is data: it must not be able to add elements to the pipeline.
    /// </summary>
    [TestClass]
    public class CameraProtocolTests
    {
        private const string RtspTail = " latency=41 udp-reconnect=1 timeout=0 do-retransmission=false ! application/x-rtp ! decodebin3 ! queue leaky=2 ! videoconvert ! video/x-raw,format=BGRA ! appsink name=outsink sync=false";
        private const string TcpTail = " ! decodebin ! queue max-size-buffers=1 leaky=2 ! videoconvert ! video/x-raw,format=BGRA ! appsink name=outsink sync=false";

        private static MAVLink.mavlink_video_stream_information_t Stream(MAVLink.VIDEO_STREAM_TYPE type, string uri)
        {
            var bytes = new byte[160];
            var text = Encoding.UTF8.GetBytes(uri);
            Array.Copy(text, bytes, text.Length);
            return new MAVLink.mavlink_video_stream_information_t {type = (byte) type, uri = bytes};
        }

        private static string Pipeline(MAVLink.VIDEO_STREAM_TYPE type, string uri)
        {
            return CameraProtocol.GStreamerPipeline(Stream(type, uri));
        }

        // gst:// is never a pipeline of its own

        [TestMethod]
        public void AGstUriOnAnRtpUdpStreamIsNotUsedAsThePipeline()
        {
            Assert.IsFalse(Pipeline(MAVLink.VIDEO_STREAM_TYPE.RTPUDP, "gst://videotestsrc ! fakesink").Contains("videotestsrc"));
        }

        [TestMethod]
        public void AGstUriOnAnUnsupportedStreamTypeIsNotUsedAsThePipeline()
        {
            Assert.IsFalse(Pipeline(MAVLink.VIDEO_STREAM_TYPE.WHEP, "gst://videotestsrc ! fakesink").Contains("videotestsrc"));
        }

        [TestMethod]
        public void AGstUriOnAnRtspStreamIsNotUsedAsThePipeline()
        {
            Assert.IsFalse(Pipeline(MAVLink.VIDEO_STREAM_TYPE.RTSP, "gst://videotestsrc ! fakesink").Contains("videotestsrc"));
        }

        [TestMethod]
        public void AGstUriOnATcpStreamIsNotUsedAsThePipeline()
        {
            Assert.IsFalse(Pipeline(MAVLink.VIDEO_STREAM_TYPE.TCP_MPEG, "gst://videotestsrc ! fakesink").Contains("videotestsrc"));
        }

        [TestMethod]
        public void AGstUriOnAnMpegTsStreamIsNotUsedAsThePipeline()
        {
            Assert.IsFalse(Pipeline(MAVLink.VIDEO_STREAM_TYPE.MPEG_TS, "gst://videotestsrc ! fakesink").Contains("videotestsrc"));
        }

        // RTSP: a uri that would add to the pipeline is refused

        [TestMethod]
        public void AnRtspUriWithASpaceIsRefused()
        {
            Assert.AreEqual("", Pipeline(MAVLink.VIDEO_STREAM_TYPE.RTSP, "rtsp://cam latency=0 ! fdsrc"));
        }

        [TestMethod]
        public void AnRtspUriWithAControlCharacterIsRefused()
        {
            Assert.AreEqual("", Pipeline(MAVLink.VIDEO_STREAM_TYPE.RTSP, "rtsp://host/\u0001s"));
        }

        [TestMethod]
        public void AnRtspUriWithADoubleQuoteIsRefused()
        {
            Assert.AreEqual("", Pipeline(MAVLink.VIDEO_STREAM_TYPE.RTSP, "rtsp://host/\"s"));
        }

        [TestMethod]
        public void AnRtspUriWithASingleQuoteIsRefused()
        {
            Assert.AreEqual("", Pipeline(MAVLink.VIDEO_STREAM_TYPE.RTSP, "rtsp://host/'s"));
        }

        [TestMethod]
        public void AnRtspUriWithABackslashIsRefused()
        {
            Assert.AreEqual("", Pipeline(MAVLink.VIDEO_STREAM_TYPE.RTSP, "rtsp://host/\\s"));
        }

        [TestMethod]
        public void AnExclamationMarkInAnRtspUriIsEncoded()
        {
            var pipeline = Pipeline(MAVLink.VIDEO_STREAM_TYPE.RTSP, "rtsp://user:p!ss@host/s");

            Assert.IsTrue(pipeline.Contains("location=rtsp://user:p%21ss@host/s "), pipeline);
        }

        [TestMethod]
        public void ATextBeforeTheSchemeCannotAddPipelineElements()
        {
            var pipeline = Pipeline(MAVLink.VIDEO_STREAM_TYPE.RTSP, "x ! y://host/path");

            Assert.IsFalse(pipeline.Contains(" ! y"), pipeline);
            Assert.IsFalse(pipeline.Contains("x !"), pipeline);
        }

        // RTSP: a valid uri keeps the pipeline it always had

        [TestMethod]
        public void AnRtspUriWithAQueryKeepsItsPipeline()
        {
            Assert.AreEqual("rtspsrc location=rtsp://192.168.1.10:554/stream?x=1&y=2" + RtspTail,
                Pipeline(MAVLink.VIDEO_STREAM_TYPE.RTSP, "rtsp://192.168.1.10:554/stream?x=1&y=2"));
        }

        [TestMethod]
        public void AnRtspUriWithPunctuationInTheCredentialsKeepsItsPipeline()
        {
            Assert.AreEqual("rtspsrc location=rtsp://user:p$+,;*(a)@host/s" + RtspTail,
                Pipeline(MAVLink.VIDEO_STREAM_TYPE.RTSP, "rtsp://user:p$+,;*(a)@host/s"));
        }

        [TestMethod]
        public void AnRtspUriWithAnIpv6HostKeepsItsPipeline()
        {
            Assert.AreEqual("rtspsrc location=rtsp://[fe80::1]:554/s" + RtspTail,
                Pipeline(MAVLink.VIDEO_STREAM_TYPE.RTSP, "rtsp://[fe80::1]:554/s"));
        }

        [TestMethod]
        public void AnRtspUriWithoutASchemeGetsTheRtspScheme()
        {
            Assert.AreEqual("rtspsrc location=rtsp://192.168.1.10:554/s" + RtspTail,
                Pipeline(MAVLink.VIDEO_STREAM_TYPE.RTSP, "192.168.1.10:554/s"));
        }

        // TCP_MPEG: the host is a name or an address, nothing else
        // (an IPv6 host in brackets is not covered here: the current pattern refuses it)

        [TestMethod]
        public void ATcpHostThatWouldAddPipelineElementsIsRefused()
        {
            Assert.AreEqual("", Pipeline(MAVLink.VIDEO_STREAM_TYPE.TCP_MPEG, "a ! filesrc location=x ! y:5000"));
        }

        [TestMethod]
        public void ATcpUriWithAnAddressKeepsItsPipeline()
        {
            Assert.AreEqual("tcpclientsrc host=192.168.1.5 port=5000" + TcpTail,
                Pipeline(MAVLink.VIDEO_STREAM_TYPE.TCP_MPEG, "tcp://192.168.1.5:5000"));
        }

        [TestMethod]
        public void ATcpUriWithAHostNameAndNoSchemeKeepsItsPipeline()
        {
            Assert.AreEqual("tcpclientsrc host=cam.local port=5000" + TcpTail,
                Pipeline(MAVLink.VIDEO_STREAM_TYPE.TCP_MPEG, "cam.local:5000"));
        }

        // UDP: only the port counts

        [TestMethod]
        public void ARtpUdpPortKeepsItsPipeline()
        {
            Assert.AreEqual("udpsrc port=5600 buffer-size=90000 ! application/x-rtp,media=(string)video,clock-rate=(int)90000,encoding-name=(string)H264 ! decodebin3 ! queue max-size-buffers=1 leaky=2 ! videoconvert ! video/x-raw,format=BGRA ! appsink name=outsink sync=false",
                Pipeline(MAVLink.VIDEO_STREAM_TYPE.RTPUDP, "5600"));
        }

        [TestMethod]
        public void AnMpegTsUriWithAPortKeepsItsPipeline()
        {
            Assert.AreEqual("udpsrc port=5600 buffer-size=90000 ! tsparse ! tsdemux ! decodebin ! queue max-size-buffers=1 leaky=2 ! videoconvert ! video/x-raw,format=BGRA ! appsink name=outsink sync=false",
                Pipeline(MAVLink.VIDEO_STREAM_TYPE.MPEG_TS, "udp://127.0.0.1:5600"));
        }

        [TestMethod]
        public void AUdpPortOfZeroIsRefused()
        {
            Assert.AreEqual("", Pipeline(MAVLink.VIDEO_STREAM_TYPE.RTPUDP, "0"));
        }

        // Unicode look-alikes become ASCII quote characters in the native call, so only printable ASCII passes

        [TestMethod]
        public void AnRtspUriWithAFullwidthDoubleQuoteIsRefused()
        {
            Assert.AreEqual("", Pipeline(MAVLink.VIDEO_STREAM_TYPE.RTSP, "rtsp://cam/a\uFF02b"));
        }

        [TestMethod]
        public void AnRtspUriWithAFullwidthExclamationMarkIsRefused()
        {
            Assert.AreEqual("", Pipeline(MAVLink.VIDEO_STREAM_TYPE.RTSP, "rtsp://cam/a\uFF01fakesrc"));
        }

        [TestMethod]
        public void AnRtspUriWithAFullwidthSingleQuoteIsRefused()
        {
            Assert.AreEqual("", Pipeline(MAVLink.VIDEO_STREAM_TYPE.RTSP, "rtsp://cam/a\uFF07b"));
        }

        [TestMethod]
        public void AnRtspUriWithAFullwidthBackslashIsRefused()
        {
            Assert.AreEqual("", Pipeline(MAVLink.VIDEO_STREAM_TYPE.RTSP, "rtsp://cam/a\uFF3Cb"));
        }

        [TestMethod]
        public void AnRtspUriWithALatinAlveolarClickIsRefused()
        {
            Assert.AreEqual("", Pipeline(MAVLink.VIDEO_STREAM_TYPE.RTSP, "rtsp://cam/\u01C3x"));
        }

        [TestMethod]
        public void AnRtspUriWithANonAsciiHostNameIsRefused()
        {
            Assert.AreEqual("", Pipeline(MAVLink.VIDEO_STREAM_TYPE.RTSP, "rtsp://c\u00E1mera/s"));
        }

        // TCP_MPEG: the host and port must be exactly a name and ASCII digits in range

        [TestMethod]
        public void ATcpHostEndingInANewlineIsRefused()
        {
            Assert.AreEqual("", Pipeline(MAVLink.VIDEO_STREAM_TYPE.TCP_MPEG, "cam\n:5000"));
        }

        [TestMethod]
        public void ATcpPortInArabicIndicDigitsIsRefused()
        {
            Assert.AreEqual("", Pipeline(MAVLink.VIDEO_STREAM_TYPE.TCP_MPEG, "cam:\u0665\u0666\u0660\u0660"));
        }

        [TestMethod]
        public void ATcpPortOfThirtyDigitsIsRefused()
        {
            Assert.AreEqual("", Pipeline(MAVLink.VIDEO_STREAM_TYPE.TCP_MPEG, "cam:" + new string('1', 30)));
        }

        [TestMethod]
        public void ATcpPortOfZeroIsRefused()
        {
            Assert.AreEqual("", Pipeline(MAVLink.VIDEO_STREAM_TYPE.TCP_MPEG, "cam:0"));
        }

        [TestMethod]
        public void ATcpPortAbove65535IsRefused()
        {
            Assert.AreEqual("", Pipeline(MAVLink.VIDEO_STREAM_TYPE.TCP_MPEG, "cam:70000"));
        }

        // UDP: a port that is not a port is refused, not thrown at

        [TestMethod]
        public void ARtpUdpPortTooLargeForAnIntIsRefused()
        {
            Assert.AreEqual("", Pipeline(MAVLink.VIDEO_STREAM_TYPE.RTPUDP, "udp://x:99999999999"));
        }

        [TestMethod]
        public void AnMpegTsPortTooLargeForAnIntIsRefused()
        {
            Assert.AreEqual("", Pipeline(MAVLink.VIDEO_STREAM_TYPE.MPEG_TS, "udp://x:99999999999"));
        }

        [TestMethod]
        public void ARtpUdpPortInArabicIndicDigitsIsRefused()
        {
            Assert.AreEqual("", Pipeline(MAVLink.VIDEO_STREAM_TYPE.RTPUDP, "udp://x:\u0665\u0666\u0660\u0660"));
        }

        [TestMethod]
        public void AnMpegTsPortInArabicIndicDigitsIsRefused()
        {
            Assert.AreEqual("", Pipeline(MAVLink.VIDEO_STREAM_TYPE.MPEG_TS, "udp://x:\u0665\u0666\u0660\u0660"));
        }
    }
}
