#import <UIKit/UIKit.h>
#import <ReplayKit/ReplayKit.h>

@interface MirrorViewController : UIViewController
@property (nonatomic, strong) UILabel *statusLabel;
@property (nonatomic, strong) UISegmentedControl *bitrateControl;
@end

@implementation MirrorViewController

- (void)viewDidLoad {
    [super viewDidLoad];
    self.view.backgroundColor = [UIColor colorWithRed:0.07 green:0.07 blue:0.09 alpha:1.0];

    UILabel *title = [[UILabel alloc] initWithFrame:CGRectMake(20, 70, self.view.bounds.size.width - 40, 36)];
    title.text = @"USB Mirror 60";
    title.textColor = [UIColor whiteColor];
    title.font = [UIFont boldSystemFontOfSize:28];
    title.textAlignment = NSTextAlignmentCenter;
    [self.view addSubview:title];

    UILabel *sub = [[UILabel alloc] initWithFrame:CGRectMake(20, 108, self.view.bounds.size.width - 40, 22)];
    sub.text = @"iOS 14.0 – 17.0 • TrollStore USB 60FPS";
    sub.textColor = [UIColor lightGrayColor];
    sub.font = [UIFont systemFontOfSize:14];
    sub.textAlignment = NSTextAlignmentCenter;
    [self.view addSubview:sub];

    UIView *card = [[UIView alloc] initWithFrame:CGRectMake(24, 155, self.view.bounds.size.width - 48, 120)];
    card.backgroundColor = [UIColor colorWithWhite:0.13 alpha:1.0];
    card.layer.cornerRadius = 14;
    [self.view addSubview:card];

    self.statusLabel = [[UILabel alloc] initWithFrame:CGRectMake(16, 15, card.bounds.size.width - 32, 90)];
    self.statusLabel.numberOfLines = 3;
    self.statusLabel.textColor = [UIColor colorWithRed:0.3 green:0.9 blue:0.5 alpha:1.0];
    self.statusLabel.font = [UIFont monospacedSystemFontOfSize:14 weight:UIFontWeightMedium];
    self.statusLabel.text = @"USB Port: 127.0.0.1:2345\nTarget:   60 FPS (Hardware H.264)\nStatus:   Ready to Broadcast";
    [card addSubview:self.statusLabel];

    // System Broadcast Picker Container
    UIView *pickerContainer = [[UIView alloc] initWithFrame:CGRectMake(24, 305, self.view.bounds.size.width - 48, 64)];
    pickerContainer.backgroundColor = [UIColor systemBlueColor];
    pickerContainer.layer.cornerRadius = 14;
    [self.view addSubview:pickerContainer];

    UILabel *btnLabel = [[UILabel alloc] initWithFrame:pickerContainer.bounds];
    btnLabel.text = @"TAP TO START / STOP MIRROR";
    btnLabel.textColor = [UIColor whiteColor];
    btnLabel.font = [UIFont boldSystemFontOfSize:16];
    btnLabel.textAlignment = NSTextAlignmentCenter;
    [pickerContainer addSubview:btnLabel];

    RPSystemBroadcastPickerView *picker = [[RPSystemBroadcastPickerView alloc] initWithFrame:pickerContainer.bounds];
    picker.preferredExtension = @"com.monorom.usbmirror60.broadcast";
    picker.showsMicrophoneButton = NO;
    for (UIView *subview in picker.subviews) {
        if ([subview isKindOfClass:[UIButton class]]) {
            subview.frame = picker.bounds;
            [(UIButton *)subview setImage:nil forState:UIControlStateNormal];
        }
    }
    [pickerContainer addSubview:picker];

    // Bitrate Selector
    UILabel *brTitle = [[UILabel alloc] initWithFrame:CGRectMake(24, 400, 200, 22)];
    brTitle.text = @"Stream Bitrate:";
    brTitle.textColor = [UIColor whiteColor];
    brTitle.font = [UIFont systemFontOfSize:15 weight:UIFontWeightSemibold];
    [self.view addSubview:brTitle];

    self.bitrateControl = [[UISegmentedControl alloc] initWithItems:@[@"12 Mbps", @"20 Mbps", @"30 Mbps"]];
    self.bitrateControl.frame = CGRectMake(24, 430, self.view.bounds.size.width - 48, 36);
    self.bitrateControl.selectedSegmentIndex = 1;
    [self.bitrateControl addTarget:self action:@selector(bitrateChanged:) forControlEvents:UIControlEventValueChanged];
    [self.view addSubview:self.bitrateControl];
    [self bitrateChanged:self.bitrateControl];
}

- (void)bitrateChanged:(UISegmentedControl *)sender {
    NSInteger mbps = (sender.selectedSegmentIndex == 0) ? 12 : (sender.selectedSegmentIndex == 1 ? 20 : 30);
    NSUserDefaults *shared = [[NSUserDefaults alloc] initWithSuiteName:@"group.com.monorom.usbmirror60"];
    [shared setInteger:mbps * 1000000 forKey:@"targetBitrate"];
    [shared synchronize];
}

@end

@interface AppDelegate : UIResponder <UIApplicationDelegate>
@property (strong, nonatomic) UIWindow *window;
@end

@implementation AppDelegate
- (BOOL)application:(UIApplication *)application didFinishLaunchingWithOptions:(NSDictionary *)launchOptions {
    self.window = [[UIWindow alloc] initWithFrame:[UIScreen mainScreen].bounds];
    self.window.rootViewController = [[MirrorViewController alloc] init];
    [self.window makeKeyAndVisible];
    return YES;
}
@end

int main(int argc, char *argv[]) {
    @autoreleasepool {
        return UIApplicationMain(argc, argv, nil, NSStringFromClass([AppDelegate class]));
    }
}
