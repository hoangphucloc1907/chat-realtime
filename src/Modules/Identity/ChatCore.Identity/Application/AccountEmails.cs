using ChatCore.Identity.Application.Ports;
using ChatCore.Identity.Domain;

namespace ChatCore.Identity.Application;

/// <summary>
/// The e-mails about accounts, in the language of the account. Never with the display name: whoever registers chooses it,
/// and could send any text to the mailbox of somebody else.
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
            ? new EmailMessage(recipient.Email, "Xác minh địa chỉ email của bạn", $"""
                Xin chào,

                Mở liên kết sau để xác minh địa chỉ email và kích hoạt tài khoản chat-core của bạn:

                {link}

                Liên kết có hiệu lực trong 24 giờ và chỉ dùng được một lần.
                Nếu bạn không đăng ký, hãy bỏ qua email này; tài khoản sẽ không được kích hoạt.
                """)
            : new EmailMessage(recipient.Email, "Verify your email address", $"""
                Hello,

                Open this link to verify your email address and activate your chat-core account:

                {link}

                The link is valid for 24 hours and works once.
                If you did not register, ignore this email; the account will not be activated.
                """);
    }

    /// <summary>
    /// To the owner of the address. While the account is not verified, nobody has shown that it belongs to them: whoever
    /// registered first chose the password, and the link sent then would activate it.
    /// </summary>
    public static EmailMessage RegistrationRepeated(EmailRecipient recipient)
    {
        var isVerified = recipient.Status is not UserStatus.Unverified;
        return recipient.Locale == "vi"
            ? new EmailMessage(recipient.Email, "Có người vừa thử đăng ký bằng địa chỉ email của bạn", $"""
                Xin chào,

                Có người vừa thử đăng ký chat-core bằng địa chỉ email này, nhưng địa chỉ đã được đăng ký trước đó.
                Tài khoản và mật khẩu không thay đổi.

                {(isVerified
                    ? "Nếu đó là bạn, hãy đăng nhập bằng tài khoản hiện có. Nếu không phải, bạn không cần làm gì."
                    : """
                      Địa chỉ này chưa được xác minh. Nếu lần đăng ký trước là của bạn, hãy dùng mật khẩu bạn đã chọn khi đó và mở liên kết trong email xác minh.
                      Nếu lần đăng ký trước không phải của bạn, đừng mở liên kết đó: nó sẽ kích hoạt tài khoản có mật khẩu do người khác chọn.
                      """)}
                """)
            : new EmailMessage(recipient.Email, "Someone tried to register with your email address", $"""
                Hello,

                Someone tried to register for chat-core with this email address, which was registered before.
                The account and its password have not changed.

                {(isVerified
                    ? "If it was you, sign in with the account you have. If it was not, there is nothing you need to do."
                    : """
                      The address is not verified yet. If the earlier registration was yours, use the password you chose then and open the link in the verification email.
                      If the earlier registration was not yours, do not open that link: it would activate an account whose password somebody else chose.
                      """)}
                """);
    }
}
