// Rule-based detection of personal and sensitive information.
// Exposes a single global: PIIGuardDetector.
const PIIGuardDetector = (() => {
  // Luhn checksum, used to cut false positives on card-like digit runs.
  function luhn(value) {
    const digits = value.replace(/\D/g, "");
    if (digits.length < 13 || digits.length > 19) return false;
    let sum = 0;
    let double = false;
    for (let i = digits.length - 1; i >= 0; i--) {
      let d = Number(digits[i]);
      if (double) {
        d *= 2;
        if (d > 9) d -= 9;
      }
      sum += d;
      double = !double;
    }
    return sum % 10 === 0;
  }

  const RULES = [
    {
      type: "SSN",
      label: "Social Security number",
      pattern: /\b\d{3}-\d{2}-\d{4}\b/g
    },
    {
      type: "CARD",
      label: "Payment card number",
      pattern: /\b(?:\d[ -]?){12,18}\d\b/g,
      validate: luhn
    },
    {
      type: "EMAIL",
      label: "Email address",
      pattern: /\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b/g
    },
    {
      type: "PHONE",
      label: "Phone number",
      pattern: /(?:\(\d{3}\)\s?|\b\d{3}[-.\s])\d{3}[-.\s]\d{4}\b/g
    },
    {
      type: "DOB",
      label: "Date of birth",
      pattern: /\b(?:DOB|date of birth|born on)[:\s]*(?:\d{1,2}[/-]\d{1,2}[/-]\d{2,4}|\d{4}-\d{2}-\d{2})\b/gi
    },
    {
      type: "MRN",
      label: "Medical record number",
      pattern: /\b(?:MRN|medical record(?: number)?|patient id)[:#\s]*[A-Z0-9-]{5,}\b/gi
    },
    {
      type: "SECRET",
      label: "API key or access token",
      pattern: /\b(?:sk-[A-Za-z0-9_-]{20,}|AKIA[0-9A-Z]{16}|ghp_[A-Za-z0-9]{36})\b/g
    }
  ];

  // Returns findings sorted by position, with overlapping matches removed.
  function detect(text) {
    if (!text) return [];
    const found = [];

    for (const rule of RULES) {
      for (const match of text.matchAll(rule.pattern)) {
        if (rule.validate && !rule.validate(match[0])) continue;
        found.push({
          type: rule.type,
          label: rule.label,
          value: match[0],
          start: match.index,
          end: match.index + match[0].length
        });
      }
    }

    found.sort((a, b) => a.start - b.start || b.end - a.end);

    const result = [];
    let lastEnd = -1;
    for (const item of found) {
      if (item.start >= lastEnd) {
        result.push(item);
        lastEnd = item.end;
      }
    }
    return result;
  }

  // Replaces each finding with a bracketed placeholder such as [SSN].
  function redact(text, findings) {
    let output = text;
    for (const item of [...findings].reverse()) {
      output = output.slice(0, item.start) + `[${item.type}]` + output.slice(item.end);
    }
    return output;
  }

  // Shows only the first and last characters so the warning never repeats the full secret.
  function mask(value) {
    if (value.length <= 4) return "****";
    return value.slice(0, 2) + "*".repeat(Math.max(4, value.length - 4)) + value.slice(-2);
  }

  return { detect, redact, mask };
})();
