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

    /// <summary>The token is in the fragment for the same reason.</summary>
    public EmailMessage PasswordReset(EmailRecipient recipient, string token)
    {
        var link = $"{options.AppUrl.TrimEnd('/')}/reset-password#token={token}";
        return recipient.Locale == "vi"
            ? new EmailMessage(recipient.Email, "Đặt lại mật khẩu chat-core của bạn", $"""
                Xin chào,

                Có người vừa yêu cầu đặt lại mật khẩu cho tài khoản chat-core của bạn. Mở liên kết sau để đặt mật khẩu mới:

                {link}

                Liên kết có hiệu lực trong 1 giờ và chỉ dùng được một lần. Các liên kết đã gửi trước đó không còn dùng được.
                Khi đặt mật khẩu mới, tài khoản sẽ được đăng xuất khỏi mọi thiết bị.
                Nếu bạn không yêu cầu, hãy bỏ qua email này; mật khẩu của bạn không thay đổi.
                """)
            : new EmailMessage(recipient.Email, "Set a new chat-core password", $"""
                Hello,

                Someone asked to reset the password of your chat-core account. Open this link to set a new one:

                {link}

                The link is valid for 1 hour and works once. Links that were sent before no longer work.
                Setting a new password signs the account out on all devices.
                If it was not you, ignore this email; your password has not changed.
                """);
    }

    /// <summary>After a reset and after a change.</summary>
    public static EmailMessage PasswordChanged(EmailRecipient recipient) => recipient.Locale == "vi"
        ? new EmailMessage(recipient.Email, "Mật khẩu chat-core của bạn vừa được thay đổi", """
            Xin chào,

            Mật khẩu của tài khoản chat-core của bạn vừa được thay đổi.

            Nếu đó là bạn, bạn không cần làm gì.
            Nếu không phải, hãy đặt lại mật khẩu ngay bằng mục quên mật khẩu ở trang đăng nhập. Việc này sẽ đăng xuất
            tài khoản khỏi mọi thiết bị.
            """)
        : new EmailMessage(recipient.Email, "Your chat-core password was changed", """
            Hello,

            The password of your chat-core account was just changed.

            If it was you, there is nothing you need to do.
            If it was not, reset the password now: choose the forgotten password option on the sign-in page. This signs
            the account out on all devices.
            """);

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
