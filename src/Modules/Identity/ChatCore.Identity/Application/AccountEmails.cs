using ChatCore.Identity.Application.Ports;

namespace ChatCore.Identity.Application;

/// <summary>
/// The e-mails about accounts, in the language of the account. Never with text that somebody entered: anybody can cause
/// these e-mails to anybody.
/// </summary>
internal sealed class AccountEmails(PublicOptions options)
{
    /// <summary>
    /// The token is in the fragment, which browsers do not send to a server: it appears neither in access logs nor in a
    /// Referer header (TH-08). The page behind the link posts it.
    /// </summary>
    public EmailMessage Verification(EmailRecipient recipient, string token)
    {
        var link = $"{options.AppUrl.TrimEnd('/')}/verify-email#token={token}";
        return recipient.Locale == "vi"
            ? new EmailMessage(recipient.Email, "Hoàn tất tạo tài khoản chat-core của bạn", $"""
                Xin chào,

                Mở liên kết sau để xác minh địa chỉ email, rồi đặt mật khẩu và tên của bạn:

                {link}

                Liên kết có hiệu lực trong 24 giờ và chỉ dùng được một lần.
                Nếu bạn không yêu cầu tạo tài khoản, hãy bỏ qua email này; tài khoản sẽ không được kích hoạt.
                """)
            : new EmailMessage(recipient.Email, "Finish creating your chat-core account", $"""
                Hello,

                Open this link to verify your email address, then set your password and your name:

                {link}

                The link is valid for 24 hours and works once.
                If you did not ask for an account, ignore this email; the account will not be activated.
                """);
    }

    /// <summary>To the owner of an account whose address is verified.</summary>
    public static EmailMessage RegistrationRepeated(EmailRecipient recipient) => recipient.Locale == "vi"
        ? new EmailMessage(recipient.Email, "Có người vừa thử đăng ký bằng địa chỉ email của bạn", """
            Xin chào,

            Có người vừa thử đăng ký chat-core bằng địa chỉ email này, nhưng địa chỉ đã có tài khoản.
            Tài khoản và mật khẩu không thay đổi.

            Nếu đó là bạn, hãy đăng nhập bằng tài khoản hiện có. Nếu không phải, bạn không cần làm gì.
            """)
        : new EmailMessage(recipient.Email, "Someone tried to register with your email address", """
            Hello,

            Someone tried to register for chat-core with this email address, which already has an account.
            The account and its password have not changed.

            If it was you, sign in with the account you have. If it was not, there is nothing you need to do.
            """);
}
