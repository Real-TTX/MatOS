# Mail through MatSMTP (mail.smtp)

The app sends its mail through **MatSMTP**, the mail relay of this server. MatOS gives it:

| Variable | What |
|---|---|
| `MATSMTP_HOST`, `MATSMTP_PORT` | the relay on Docker's network |
| `MATSMTP_USERNAME`, `MATSMTP_PASSWORD` | the app's sign-in at the relay |
| `MATSMTP_FROM` | the address the app sends from |
| `MATSMTP_TLS` | `none`, `starttls` or `tls` |

- Send with MailKit version `5.0.0` in .NET (`SecureSocketOptions.None`, `StartTls` or `SslOnConnect` by `MATSMTP_TLS`). Write all four usings:
  `using MailKit; using MailKit.Net.Smtp; using MailKit.Security; using MimeKit;` — in MailKit 5 `SendAsync(MimeMessage)` is an extension in the namespace
  `MailKit`, and without `using MailKit;` it does not compile. Or
  `nodemailer` version `6.9.16` in Node (`secure: true` only for `tls`, `requireTLS: true` for `starttls`, `ignoreTLS: true` for `none`).
  Always authenticate with the username and password. The sender is `MATSMTP_FROM`; the app's name is its display name.
- Without `MATSMTP_HOST` the app does not send mail and says so where mail would go out; nothing else fails.
- Send mail outside the request when it may take a moment (a background queue), and never let a failed mail lose the person's data:
  save first, then send, and show "the mail could not be sent" when it failed.
- Mails are short and plain: a subject that says what happened, a text with a link to the thing in the app (`MAT_PUBLIC_URL` is the
  app's public address when it has one).
