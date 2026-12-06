import Foundation

/// A small, presentation-only preview. Never uses tool results or hidden reasoning.
struct AgentExecutionPreview: Equatable {
  let title: String
  let lines: [String]
  let status: AgentActivityStatus
  let additionalActive: Int

  static func make(_ activities: [AgentCommandActivity], isStreaming: Bool = true) -> Self {
    let running = isStreaming ? activities.filter { $0.status == .running } : []
    let pending = isStreaming ? activities.filter { $0.status == .pending } : []
    // Stable input order prevents concurrent completions from shuffling the preview.
    guard let selected = running.first ?? pending.first ?? activities.last else {
      return Self(
        title: "Execution", lines: ["No executions yet"], status: .pending, additionalActive: 0)
    }
    let status: AgentActivityStatus =
      !isStreaming && (selected.status == .running || selected.status == .pending)
      ? .cancelled : selected.status
    let input = selected.blocks.first?.text ?? ""
    if selected.primaryKind == .shellCommand {
      let meaningful = input.prefix(8192).components(separatedBy: .newlines)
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

  static func safeText(_ raw: String) -> String {
    let text = String(
      String.UnicodeScalarView(
        raw.unicodeScalars.filter {
          $0.properties.generalCategory != .control && $0.properties.generalCategory != .format
        }))
    let sensitive =
      #"(?i)(password|passwd|secret|token|authorization|credential|cookie|api[_-]?key|private[_-]?key|<thinking|<analysis|internal_instruction|--header\b|(?:^|\s)-[Hu]\s|\b(?:sk-|ghp_|github_pat_|AKIA)[A-Za-z0-9_-]+|\b[A-Za-z0-9_+/=-]{40,})"#
    if text.range(of: sensitive, options: .regularExpression) != nil
      || text.range(of: #"\b[A-Z_][A-Z0-9_]*\s*="#, options: .regularExpression) != nil
    {
      return "[Sensitive content hidden]"
    }
    // Remove credentials, signed query parameters and fragments from URLs.
    var value = text
    if let regex = try? NSRegularExpression(pattern: #"https?://[^\s\"'<>]+"#) {
      for match in regex.matches(in: value, range: NSRange(value.startIndex..., in: value))
        .reversed()
      {
        guard let range = Range(match.range, in: value),
          var url = URLComponents(string: String(value[range]))
        else { continue }
        url.user = nil
        url.password = nil
        url.query = nil
        url.fragment = nil
        value.replaceSubrange(range, with: url.string ?? "[URL]")
      }
    }
    return value.count > 140 ? String(value.prefix(139)) + "…" : value
  }
}

extension Array where Element == String {
  fileprivate var nonemptyPreview: [String] { isEmpty ? ["No input preview available"] : self }
}
