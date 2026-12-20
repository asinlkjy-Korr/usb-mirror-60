SDK := $(shell xcrun --sdk iphoneos --show-sdk-path)
CC := xcrun -sdk iphoneos clang
ARCH := -arch arm64
MIN_IOS := -miphoneos-version-min=14.0
CFLAGS := $(ARCH) -isysroot $(SDK) $(MIN_IOS) -fobjc-arc -O2

BUILD_DIR := build
APP_DIR := $(BUILD_DIR)/Payload/USBMirror60.app
EXT_DIR := $(APP_DIR)/PlugIns/BroadcastExtension.appex
IPA_NAME := USBMirror60-TrollStore.ipa

.PHONY: all clean ipa

all: ipa

$(APP_DIR)/USBMirror60: main.m Info.plist
	mkdir -p $(APP_DIR)
	$(CC) $(CFLAGS) \
		-framework UIKit \
		-framework Foundation \
		-framework ReplayKit \
		main.m -o $(APP_DIR)/USBMirror60
	cp Info.plist $(APP_DIR)/Info.plist

$(EXT_DIR)/BroadcastExtension: extension/SampleHandler.m extension/Info.plist
	mkdir -p $(EXT_DIR)
	$(CC) $(CFLAGS) -application-extension \
		-framework Foundation \
		-framework ReplayKit \
		-framework VideoToolbox \
		-framework CoreMedia \
		-framework CoreVideo \
		extension/SampleHandler.m -o $(EXT_DIR)/BroadcastExtension
	cp extension/Info.plist $(EXT_DIR)/Info.plist

sign: $(APP_DIR)/USBMirror60 $(EXT_DIR)/BroadcastExtension
	ldid -Sextension/entitlements.plist $(EXT_DIR)/BroadcastExtension
	ldid -Sentitlements.plist $(APP_DIR)/USBMirror60

ipa: sign
	cd $(BUILD_DIR) && zip -r ../$(IPA_NAME) Payload

clean:
	rm -rf $(BUILD_DIR) $(IPA_NAME)
