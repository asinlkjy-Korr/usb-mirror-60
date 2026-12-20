#import <ReplayKit/ReplayKit.h>
#import <VideoToolbox/VideoToolbox.h>
#import <sys/socket.h>
#import <netinet/in.h>
#import <netinet/tcp.h>
#import <unistd.h>
#import <signal.h>

@interface SampleHandler : RPBroadcastSampleHandler {
    VTCompressionSessionRef _compressionSession;
    int _serverSocket;
    int _clientSocket;
    dispatch_queue_t _encodeQueue;
    int64_t _frameCount;
    int32_t _encWidth;
    int32_t _encHeight;
}
- (void)sendEncodedSampleBuffer:(CMSampleBufferRef)sampleBuffer;
@end

static void CompressionOutputCallback(void *outputCallbackRefCon, void *sourceFrameRefCon, OSStatus status, VTEncodeInfoFlags infoFlags, CMSampleBufferRef sampleBuffer) {
    if (status != noErr || !sampleBuffer) return;
    SampleHandler *handler = (__bridge SampleHandler *)outputCallbackRefCon;
    [handler sendEncodedSampleBuffer:sampleBuffer];
}

@implementation SampleHandler

- (void)broadcastStartedWithSetupInfo:(NSDictionary<NSString *,NSObject *> *)setupInfo {
    signal(SIGPIPE, SIG_IGN);
    _encodeQueue = dispatch_queue_create("com.monorom.usbmirror60.encode", DISPATCH_QUEUE_SERIAL);
    _clientSocket = -1;
    _serverSocket = -1;
    [self startLocalTCPServerOnPort:2345];
}

- (void)startLocalTCPServerOnPort:(uint16_t)port {
    _serverSocket = socket(AF_INET, SOCK_STREAM, 0);
    if (_serverSocket < 0) return;

    int yes = 1;
    setsockopt(_serverSocket, SOL_SOCKET, SO_REUSEADDR, &yes, sizeof(yes));

    struct sockaddr_in addr;
    memset(&addr, 0, sizeof(addr));
    addr.sin_family = AF_INET;
    addr.sin_addr.s_addr = htonl(INADDR_ANY);
    addr.sin_port = htons(port);

    if (bind(_serverSocket, (struct sockaddr *)&addr, sizeof(addr)) == 0) {
        listen(_serverSocket, 1);
        dispatch_async(dispatch_get_global_queue(DISPATCH_QUEUE_PRIORITY_DEFAULT, 0), ^{
            while (self->_serverSocket >= 0) {
                int client = accept(self->_serverSocket, NULL, NULL);
                if (client >= 0) {
                    int nodelay = 1;
                    int nosigpipe = 1;
                    setsockopt(client, IPPROTO_TCP, TCP_NODELAY, &nodelay, sizeof(nodelay));
                    setsockopt(client, SOL_SOCKET, SO_NOSIGPIPE, &nosigpipe, sizeof(nosigpipe));

                    dispatch_sync(self->_encodeQueue, ^{
                        if (self->_clientSocket >= 0) close(self->_clientSocket);
                        self->_clientSocket = client;
                        if (self->_compressionSession) {
                            VTCompressionSessionInvalidate(self->_compressionSession);
                            CFRelease(self->_compressionSession);
                            self->_compressionSession = NULL;
                        }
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

    _encWidth = width;
    _encHeight = height;

    NSUserDefaults *shared = [[NSUserDefaults alloc] initWithSuiteName:@"group.com.monorom.usbmirror60"];
    NSInteger bitrate = [shared integerForKey:@"targetBitrate"];
    if (bitrate <= 0) bitrate = 16000000;

    OSStatus status = VTCompressionSessionCreate(NULL, width, height, kCMVideoCodecType_H264, NULL, NULL, NULL, CompressionOutputCallback, (__bridge void *)self, &_compressionSession);
    if (status != noErr || !_compressionSession) return;

    VTSessionSetProperty(_compressionSession, kVTCompressionPropertyKey_RealTime, kCFBooleanTrue);
    VTSessionSetProperty(_compressionSession, kVTCompressionPropertyKey_ProfileLevel, kVTProfileLevel_H264_High_AutoLevel);
    VTSessionSetProperty(_compressionSession, kVTCompressionPropertyKey_AllowFrameReordering, kCFBooleanFalse);

    int fps = 60;
    CFNumberRef fpsRef = CFNumberCreate(NULL, kCFNumberIntType, &fps);
    VTSessionSetProperty(_compressionSession, kVTCompressionPropertyKey_ExpectedFrameRate, fpsRef);
    CFRelease(fpsRef);

    int keyInterval = 30;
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

    @autoreleasepool {
        CVImageBufferRef imageBuffer = CMSampleBufferGetImageBuffer(sampleBuffer);
        if (!imageBuffer) return;

        int32_t width = (int32_t)CVPixelBufferGetWidth(imageBuffer);
        int32_t height = (int32_t)CVPixelBufferGetHeight(imageBuffer);

        // Ensure even dimensions required by H.264 hardware encoder
        width &= ~1;
        height &= ~1;

        dispatch_sync(_encodeQueue, ^{
            if (self->_clientSocket < 0) return;

            if (!self->_compressionSession || self->_encWidth != width || self->_encHeight != height) {
                [self setupEncoderWithWidth:width height:height];
            }
            if (!self->_compressionSession) return;

            CMTime pts = CMTimeMake(self->_frameCount++, 60);
            VTCompressionSessionEncodeFrame(self->_compressionSession, imageBuffer, pts, kCMTimeInvalid, NULL, NULL, NULL);
        });
    }
}

- (void)sendEncodedSampleBuffer:(CMSampleBufferRef)sampleBuffer {
    if (_clientSocket < 0) return;

    @autoreleasepool {
        NSMutableData *packet = [NSMutableData dataWithCapacity:65536];
        const uint8_t startCode[4] = {0x00, 0x00, 0x00, 0x01};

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
        if (CMBlockBufferGetDataPointer(dataBuffer, 0, NULL, &totalLength, &dataPointer) == noErr && totalLength > 4) {
            size_t offset = 0;
            while (offset + 4 <= totalLength) {
                uint32_t nalLength = 0;
                memcpy(&nalLength, dataPointer + offset, 4);
                nalLength = CFSwapInt32BigToHost(nalLength);
                if (offset + 4 + nalLength > totalLength) break;

                [packet appendBytes:startCode length:4];
                [packet appendBytes:(dataPointer + offset + 4) length:nalLength];
                offset += 4 + nalLength;
            }
        }

        if (packet.length == 0) return;

        uint32_t payloadLen = CFSwapInt32HostToBig((uint32_t)packet.length);
        ssize_t hSent = send(_clientSocket, &payloadLen, 4, 0);
        ssize_t bSent = (hSent == 4) ? send(_clientSocket, packet.bytes, packet.length, 0) : -1;

        if (bSent <= 0) {
            close(_clientSocket);
            _clientSocket = -1;
        }
    }
}

- (void)broadcastFinished {
    if (_serverSocket >= 0) { close(_serverSocket); _serverSocket = -1; }
    dispatch_sync(_encodeQueue, ^{
        if (self->_clientSocket >= 0) { close(self->_clientSocket); self->_clientSocket = -1; }
        if (self->_compressionSession) {
            VTCompressionSessionInvalidate(self->_compressionSession);
            CFRelease(self->_compressionSession);
            self->_compressionSession = NULL;
        }
    });
}

@end
