using System.Windows;

namespace SmartSqlTools.Tools3000.Remote
{
    /// <summary>
    /// 加密通道内的双向审批窗口：先核对 6 位验证码，再决定是否放行。
    /// </summary>
    public partial class RemoteApprovalWindow : Window
    {
        private readonly RemoteApprovalInfo _info;

        public RemoteApprovalWindow(RemoteApprovalInfo info)
        {
            InitializeComponent();
            _info = info;
            if (info != null)
            {
                TextTitle.Text = string.Equals(info.Role, "host", System.StringComparison.OrdinalIgnoreCase)
                    ? "有人请求控制本机"
                    : "确认连接远端设备";
                TextCode.Text = string.IsNullOrWhiteSpace(info.VerificationCode) ? "------" : info.VerificationCode;
                TextPeer.Text = "对端：" + (string.IsNullOrWhiteSpace(info.Peer) ? "未知" : info.Peer);
                TextCipher.Text = "加密：" + (string.IsNullOrWhiteSpace(info.Cipher) ? "未知" : info.Cipher);
                TextFingerprint.Text = "对端公钥指纹：" + (string.IsNullOrWhiteSpace(info.RemoteFingerprint) ? "未知" : info.RemoteFingerprint);
            }
        }

        private void BtnAllow_Click(object sender, RoutedEventArgs e)
        {
            if (ChkConfirmed.IsChecked != true)
            {
                MessageBox.Show(this, "请先核对两台设备的验证码并勾选确认。", "远程配对",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (_info != null)
            {
                _info.Remember = ChkRemember.IsChecked == true;
            }
            DialogResult = true;
        }

        private void BtnDeny_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
