#import <ReplayKit/ReplayKit.h>
#import <VideoToolbox/VideoToolbox.h>
#import <sys/socket.h>
#import <netinet/in.h>
#import <netinet/tcp.h>
#import <unistd.h>

@interface SampleHandler : RPBroadcastSampleHandler {
    VTCompressionSessionRef _compressionSession;
    int _serverSocket;
    int _clientSocket;
    dispatch_queue_t _netQueue;
    int64_t _frameCount;
}
@end

static void CompressionOutputCallback(void *outputCallbackRefCon, void *sourceFrameRefCon, OSStatus status, VTEncodeInfoFlags infoFlags, CMSampleBufferRef sampleBuffer) {
    if (status != noErr || !sampleBuffer) return;
    SampleHandler *handler = (__bridge SampleHandler *)outputCallbackRefCon;
    [handler sendEncodedSampleBuffer:sampleBuffer];
}

@implementation SampleHandler

- (void)broadcastStartedWithSetupInfo:(NSDictionary<NSString *,NSObject *> *)setupInfo {
    _netQueue = dispatch_queue_create("com.monorom.usbmirror60.net", DISPATCH_QUEUE_SERIAL);
    _clientSocket = -1;
    [self startLocalTCPServerOnPort:2345];
}

- (void)startLocalTCPServerOnPort:(uint16_t)port {
    _serverSocket = socket(AF_INET, SOCK_STREAM, 0);
    int yes = 1;
    setsockopt(_serverSocket, SOL_SOCKET, SO_REUSEADDR, &yes, sizeof(yes));

    struct sockaddr_in addr;
    memset(&addr, 0, sizeof(addr));
    addr.sin_family = AF_INET;
    addr.sin_addr.s_addr = htonl(INADDR_LOOPBACK); // Localhost only; usbmuxd tunnels USB to this port
    addr.sin_port = htons(port);

    if (bind(_serverSocket, (struct sockaddr *)&addr, sizeof(addr)) == 0) {
        listen(_serverSocket, 1);
        dispatch_async(dispatch_get_global_queue(DISPATCH_QUEUE_PRIORITY_DEFAULT, 0), ^{
            while (self->_serverSocket >= 0) {
                int client = accept(self->_serverSocket, NULL, NULL);
                if (client >= 0) {
                    int nodelay = 1;
                    setsockopt(client, IPPROTO_TCP, TCP_NODELAY, &nodelay, sizeof(nodelay));
                    dispatch_sync(self->_netQueue, ^{
                        if (self->_clientSocket >= 0) close(self->_clientSocket);
                        self->_clientSocket = client;
                    });
                }
            }
        });
    }
}

- (void)setupEncoderWithWidth:(int32_t)width height:(int32_t)height {
    if (_compressionSession) {
        VTCompressionSessionInvalidate(_compressionSession);
        CFRelease(_compressionSession);
        _compressionSession = NULL;
    }

    NSUserDefaults *shared = [[NSUserDefaults alloc] initWithSuiteName:@"group.com.monorom.usbmirror60"];
    NSInteger bitrate = [shared integerForKey:@"targetBitrate"];
    if (bitrate <= 0) bitrate = 20000000; // Default 20 Mbps

    VTCompressionSessionCreate(NULL, width, height, kCMVideoCodecType_H264, NULL, NULL, NULL, CompressionOutputCallback, (__bridge void *)self, &_compressionSession);
    VTSessionSetProperty(_compressionSession, kVTCompressionPropertyKey_RealTime, kCFBooleanTrue);
    VTSessionSetProperty(_compressionSession, kVTCompressionPropertyKey_ProfileLevel, kVTProfileLevel_H264_High_AutoLevel);
    VTSessionSetProperty(_compressionSession, kVTCompressionPropertyKey_AllowFrameReordering, kCFBooleanFalse);
    
    int fps = 60;
    CFNumberRef fpsRef = CFNumberCreate(NULL, kCFNumberIntType, &fps);
    VTSessionSetProperty(_compressionSession, kVTCompressionPropertyKey_ExpectedFrameRate, fpsRef);
    CFRelease(fpsRef);

    int keyInterval = 60;
    CFNumberRef keyRef = CFNumberCreate(NULL, kCFNumberIntType, &keyInterval);
    VTSessionSetProperty(_compressionSession, kVTCompressionPropertyKey_MaxKeyFrameInterval, keyRef);
    CFRelease(keyRef);

    int br = (int)bitrate;
    CFNumberRef brRef = CFNumberCreate(NULL, kCFNumberIntType, &br);
    VTSessionSetProperty(_compressionSession, kVTCompressionPropertyKey_AverageBitRate, brRef);
    CFRelease(brRef);

    VTCompressionSessionPrepareToEncodeFrames(_compressionSession);
}

- (void)processSampleBuffer:(CMSampleBufferRef)sampleBuffer withType:(RPSampleBufferType)sampleBufferType {
    if (sampleBufferType != RPSampleBufferTypeVideo) return;
    CVImageBufferRef imageBuffer = CMSampleBufferGetImageBuffer(sampleBuffer);
    if (!imageBuffer) return;

    int32_t width = (int32_t)CVPixelBufferGetWidth(imageBuffer);
    int32_t height = (int32_t)CVPixelBufferGetHeight(imageBuffer);

    if (!_compressionSession) {
        [self setupEncoderWithWidth:width height:height];
    }

    CMTime pts = CMTimeMake(_frameCount++, 60);
    VTCompressionSessionEncodeFrame(_compressionSession, imageBuffer, pts, kCMTimeInvalid, NULL, NULL, NULL);
}

- (void)sendEncodedSampleBuffer:(CMSampleBufferRef)sampleBuffer {
    dispatch_async(_netQueue, ^{
        if (self->_clientSocket < 0) return;

        NSMutableData *packet = [NSMutableData data];
        const uint8_t startCode[4] = {0x00, 0x00, 0x00, 0x01};

        // Check for keyframe to prepend SPS/PPS
        CFArrayRef attachments = CMSampleBufferGetSampleAttachmentsArray(sampleBuffer, false);
        BOOL isKeyframe = NO;
        if (attachments && CFArrayGetCount(attachments) > 0) {
            CFDictionaryRef dict = CFArrayGetValueAtIndex(attachments, 0);
            isKeyframe = !CFDictionaryContainsKey(dict, kCMSampleAttachmentKey_NotSync);
        }

        if (isKeyframe) {
            CMFormatDescriptionRef format = CMSampleBufferGetFormatDescription(sampleBuffer);
            const uint8_t *sps, *pps;
            size_t spsSize, ppsSize, spsCount, ppsCount;
            if (CMVideoFormatDescriptionGetH264ParameterSetAtIndex(format, 0, &sps, &spsSize, &spsCount, NULL) == noErr &&
                CMVideoFormatDescriptionGetH264ParameterSetAtIndex(format, 1, &pps, &ppsSize, &ppsCount, NULL) == noErr) {
                [packet appendBytes:startCode length:4];
                [packet appendBytes:sps length:spsSize];
                [packet appendBytes:startCode length:4];
                [packet appendBytes:pps length:ppsSize];
            }
        }

        CMBlockBufferRef dataBuffer = CMSampleBufferGetDataBuffer(sampleBuffer);
        size_t totalLength = 0;
        char *dataPointer = NULL;
        if (CMBlockBufferGetDataPointer(dataBuffer, 0, NULL, &totalLength, &dataPointer) == noErr) {
            size_t offset = 0;
            while (offset < totalLength - 4) {
                uint32_t nalLength = 0;
                memcpy(&nalLength, dataPointer + offset, 4);
                nalLength = CFSwapInt32BigToHost(nalLength);
                [packet appendBytes:startCode length:4];
                [packet appendBytes:(dataPointer + offset + 4) length:nalLength];
                offset += 4 + nalLength;
            }
        }

        uint32_t payloadLen = CFSwapInt32HostToBig((uint32_t)packet.length);
        send(self->_clientSocket, &payloadLen, 4, 0);
        ssize_t sent = send(self->_clientSocket, packet.bytes, packet.length, 0);
        if (sent <= 0) {
            close(self->_clientSocket);
            self->_clientSocket = -1;
        }
    });
}

- (void)broadcastFinished {
    if (_serverSocket >= 0) { close(_serverSocket); _serverSocket = -1; }
    if (_clientSocket >= 0) { close(_clientSocket); _clientSocket = -1; }
    if (_compressionSession) {
        VTCompressionSessionInvalidate(_compressionSession);
        CFRelease(_compressionSession);
        _compressionSession = NULL;
    }
}

@end
