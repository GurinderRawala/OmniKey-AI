import Foundation

/// A small, presentation-only preview. Never uses tool results or hidden reasoning.
struct AgentExecutionPreview: Equatable {
  let title: String
  let lines: [String]
  let status: AgentActivityStatus
  let additionalActive: Int

  var singleLineSummary: String { "\(title): \(lines.first ?? "No input preview available")" }

  static func make(
    _ activities: [AgentCommandActivity], isStreaming: Bool = true, activeOnly: Bool = false
  ) -> Self {
    let running = isStreaming ? activities.filter { $0.status == .running } : []
    let pending = isStreaming ? activities.filter { $0.status == .pending } : []
    if activeOnly && running.isEmpty && pending.isEmpty {
      return Self(
        title: "Agent", lines: ["Preparing the next step…"], status: .pending, additionalActive: 0)
    }
    // Stable input order prevents concurrent completions from shuffling the preview.
    guard let selected = running.first ?? pending.first ?? activities.last else {
      return Self(
        title: "Execution", lines: ["No executions yet"], status: .pending, additionalActive: 0)
    }
    let status: AgentActivityStatus =
      !isStreaming && (selected.status == .running || selected.status == .pending)
      ? .cancelled : selected.status
    let input = String((selected.blocks.first?.text ?? "").prefix(16_384))
    if selected.primaryKind == .shellCommand {
      let meaningful = redactedText(String(input.prefix(8192))).components(separatedBy: .newlines)
        .map { $0.trimmingCharacters(in: .whitespaces) }
        .filter { !$0.isEmpty && !$0.hasPrefix("#") && !$0.hasPrefix("set -") }
      return Self(
        title: "Shell script", lines: Array(meaningful.prefix(2)).map(safeText).nonemptyPreview,
        status: status, additionalActive: max(0, running.count + pending.count - 1))
    }
    var name = AgentTimelineSummarizer.toolName(in: input)
    if name == nil, input.hasPrefix("Calling MCP tool: ") { name = String(input.dropFirst(18)) }
    if name == nil, input.hasPrefix("Searching the web for: ") { name = "web_search" }
    if name == nil, input.hasPrefix("Fetching URL: ") { name = "web_fetch" }
    let title =
      name.map { safeText(AgentTimelineSummarizer.friendlyToolName($0)) } ?? selected.title
    var details: [String] = []
    if let range = input.range(of: "\nInput:\n"), input.utf8.count <= 16_384,
      let data = String(input[range.upperBound...]).data(using: .utf8),
      let args = try? JSONSerialization.jsonObject(with: data) as? [String: Any]
    {
      // Deliberately omit headers, bodies, prompts, environment and arbitrary nested data.
      for key in ["repository", "path", "file_path", "url", "query", "state", "limit"] {
        guard let value = args[key], value is String || value is NSNumber else { continue }
        details.append("\(key): \(safeText(String(describing: value)))")
        if details.count == 2 { break }
      }
    } else if input.hasPrefix("Searching the web for: ") {
      details = [safeText(String(input.dropFirst(23)))]
    } else if input.hasPrefix("Fetching URL: ") {
      details = [safeText(String(input.dropFirst(14)))]
    }
    return Self(
      title: title, lines: details.nonemptyPreview, status: status,
      additionalActive: max(0, running.count + pending.count - 1))
  }

  /// Preview-only sanitization; never changes persisted scripts or execution input.
  /// Whole sensitive values (including quoted whitespace) are replaced, so the
  /// executable and non-sensitive arguments remain useful at a glance.
  static func safeText(_ raw: String) -> String {
    var value = String(
      String.UnicodeScalarView(
        redactedText(raw).unicodeScalars.map {
          $0.properties.generalCategory == .control ? Unicode.Scalar(" ") : $0
        }.filter { $0.properties.generalCategory != .format }))
    if let regex = try? NSRegularExpression(pattern: #"[a-zA-Z][a-zA-Z0-9+.-]*://[^\s\"'<>]+"#) {
      for match in regex.matches(in: value, range: NSRange(value.startIndex..., in: value))
        .reversed()
      {
        guard let range = Range(match.range, in: value) else { continue }
        guard var url = URLComponents(string: String(value[range])) else {
          value.replaceSubrange(range, with: "[redacted URL]")
          continue
        }
        url.user = nil
        url.password = nil
        url.query = nil
        url.fragment = nil
        value.replaceSubrange(range, with: url.string ?? "[redacted URL]")
      }
    }
    value = value.split(whereSeparator: \.isWhitespace).joined(separator: " ")
    return value.count > 140 ? String(value.prefix(139)) + "…" : value
  }

  private static func redactedText(_ raw: String) -> String {
    let joined = String(raw.prefix(16_384)).replacingOccurrences(of: "\\\n", with: "")
    var value = String(
      String.UnicodeScalarView(
        joined.unicodeScalars.filter {
          $0.properties.generalCategory != .format
            && ($0.properties.generalCategory != .control
              || CharacterSet.whitespacesAndNewlines.contains($0))
        }))
    for (pattern, replacement) in redactions {
      value = value.replacingOccurrences(
        of: pattern, with: replacement, options: .regularExpression)
    }
    return value
  }

  private static let redactions: [(String, String)] = {
    let argument = #"(?:"(?:\\.|[^"\\])*(?:"|$)|'[^']*(?:'|$)|(?:\\.|[^\s;&|\\'\"]))+"#
    return [
      (
        #"(?is)-----BEGIN [^-]*PRIVATE KEY-----.*?(?:-----END [^-]*PRIVATE KEY-----|$)"#,
        "[redacted private key]"
      ),
      (
        #"(?is)<(?:thinking|analysis|internal_instruction)\b[^>]*>.*"#,
        "[redacted internal content]"
      ),
      (
        #"(?i)("(?:password|passwd|secret|token|authorization|credential|cookie|api[_-]?key|private[_-]?key)"\s*:\s*)"(?:\\.|[^"\\])*(?:"|$)"#,
        "$1\"[redacted]\""
      ),
      (#"(?i)(\b(?:proxy-)?authorization\s*[:=]\s*)(?:Basic|Bearer)\s+[^\s\"']+"#, "$1[redacted]"),
      // Environment assignments can contain credentials under arbitrary names.
      (#"(\b[A-Z_][A-Z0-9_]*\s*=\s*)"# + argument, "$1[redacted]"),
      (
        #"(?i)((?:--?(?:[a-z0-9_-]*(?:password|passwd|token|secret|api[-_]?key|credential)|cookie|authorization|header|user|oauth2-bearer)|-[Hub])(?:=|\s+))"#
          + argument, "$1[redacted]"
      ),
      (
        #"(?i)((?:password|passwd|secret|token|authorization|credential|cookie|api[_-]?key|private[_-]?key)\s*[=:]\s*)"#
          + argument, "$1[redacted]"
      ),
      (#"(^|\s)(-[Hub])"# + argument, "$1$2[redacted]"),
      (#"(?i)(\bsshpass\s+-p\s*)"# + argument, "$1[redacted]"),
      (#"(?i)\bBearer\s+[^\s\"']+"#, "Bearer [redacted]"),
      (
        #"\b(?:sk-[A-Za-z0-9_-]+|gh[pousr]_[A-Za-z0-9_]+|github_pat_[A-Za-z0-9_]+|AKIA[A-Z0-9]+)\b"#,
        "[redacted]"
      ),
      (#"\beyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+"#, "[redacted]"),
      (#"\b[A-Za-z0-9_+=-]{40,}\b"#, "[redacted]"),
    ]
  }()
}

extension Array where Element == String {
  fileprivate var nonemptyPreview: [String] { isEmpty ? ["No input preview available"] : self }
}
