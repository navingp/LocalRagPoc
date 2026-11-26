# PII Guard for Microsoft Edge

A Manifest V3 extension that checks your message before it is sent to a chatbot or website. If it finds personal or sensitive information, it shows a warning and lets you choose what to do.

## What it detects

| Type | Example |
|---|---|
| Social Security number | `123-45-6789` |
| Payment card number (Luhn-checked) | `4111 1111 1111 1111` |
| Email address | `jane@example.com` |
| Phone number | `(555) 123-4567` |
| Date of birth | `DOB: 04/12/1985` |
| Medical record number | `MRN: 00482913` |
| API key or access token | `sk-...`, `AKIA...`, `ghp_...` |

## Options in the warning

- **Redact & send**: replaces each item with a placeholder such as `[SSN]`, then sends.
- **Edit**: closes the warning so you can change the message.
- **Send anyway**: sends the message unchanged.
- **Cancel**: closes the warning and keeps the message in the box.

## Install in Edge

1. Open `edge://extensions`.
2. Turn on **Developer mode** (bottom left).
3. Click **Load unpacked** and select this `pii-guard-edge` folder.
4. Open a chatbot and type a test message such as `My SSN is 123-45-6789`, then press Enter.

To share the extension, use the zipped package. Recipients load the unzipped folder the same way.

## Limitations

- Detection is rule-based. It does not detect names or free-text diagnoses, which need a language model or a named-entity model.
- Expect some false positives and misses. This tool reduces risk. It does not guarantee compliance with HIPAA, GDPR or any other regulation.
- It checks text when you press Enter or click a send button. It does not check pasted files, uploads, or text sent by other means.
- Chat sites change their markup often. If the warning stops appearing on a site, the send button or input detection may need an update.
