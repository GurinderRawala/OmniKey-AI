import Combine
import Foundation

// MARK: - Timeline entry for sequential rendering

enum TimelineEntryKind {
    case agentMessage
    case terminalOutput
    case webCall
    case imageRendering
    case mcpCall
}

struct TimelineEntry: Identifiable {
    let id = UUID()
    let kind: TimelineEntryKind
    let text: String
}

// MARK: - Compact history entry returned by GET /api/agent/sessions/:id/messages

/// Optional ISO-8601 metadata; absent or malformed dates never break history.
private func historyDate(_ value: String?) -> Date? {
    guard let value else { return nil }
    let formatter = ISO8601DateFormatter()
    formatter.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
    return formatter.date(from: value) ?? ISO8601DateFormatter().date(from: value)
}

struct SessionHistoryEntry: Decodable, Identifiable {
    let id: String
    let role: String   // "user" or "assistant"
    let text: String
    let blocks: [SessionHistoryBlock]?
    let sentAt: Date?
    /// Snapshot saved for this assistant final (legacy, block-less history).
    let sessionDiff: SavedSessionDiff?

    enum CodingKeys: String, CodingKey { case id, role, text, blocks, sessionDiff, sentAt, createdAt }

    init(id: String, role: String, text: String, blocks: [SessionHistoryBlock]? = nil, sessionDiff: SavedSessionDiff? = nil, sentAt: Date? = nil) {
        self.id = id
        self.role = role
        self.text = text
        self.blocks = blocks
        self.sentAt = sentAt
        self.sessionDiff = sessionDiff
    }

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        id = try c.decode(String.self, forKey: .id)
        role = try c.decode(String.self, forKey: .role)
        text = try c.decode(String.self, forKey: .text)
        blocks = try c.decodeIfPresent([SessionHistoryBlock].self, forKey: .blocks)
        sentAt = historyDate((try? c.decode(String.self, forKey: .sentAt))
            ?? (try? c.decode(String.self, forKey: .createdAt)))
        // A malformed optional snapshot never breaks history loading.
        sessionDiff = try? c.decodeIfPresent(SavedSessionDiff.self, forKey: .sessionDiff)
    }
}

struct SessionHistoryBlock: Decodable, Identifiable {
    let id: String
    let kind: String
    let text: String
    let sentAt: Date?
    let workingDirectory: String?
    let activityId: String?
    let activityPhase: ChatActivityPhase?
    let contentLength: Int?
    let isContentTruncated: Bool?
    let contentId: String?
    /// Snapshot bound to this `finalAnswer` block, if one was saved.
    let sessionDiff: SavedSessionDiff?

    enum CodingKeys: String, CodingKey {
        case sentAt, createdAt, id, kind, text, workingDirectory, activityId, activityPhase, contentLength, isContentTruncated, contentId, sessionDiff
    }

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        id = try c.decode(String.self, forKey: .id)
        kind = try c.decode(String.self, forKey: .kind)
        text = try c.decode(String.self, forKey: .text)
        sentAt = historyDate((try? c.decode(String.self, forKey: .sentAt))
            ?? (try? c.decode(String.self, forKey: .createdAt)))
        workingDirectory = try c.decodeIfPresent(String.self, forKey: .workingDirectory)
        activityId = try c.decodeIfPresent(String.self, forKey: .activityId)
        activityPhase = try c.decodeIfPresent(ChatActivityPhase.self, forKey: .activityPhase)
        contentLength = try c.decodeIfPresent(Int.self, forKey: .contentLength)
        isContentTruncated = try c.decodeIfPresent(Bool.self, forKey: .isContentTruncated)
        contentId = try c.decodeIfPresent(String.self, forKey: .contentId)
        sessionDiff = try? c.decodeIfPresent(SavedSessionDiff.self, forKey: .sessionDiff)
    }
}

struct SessionHistoryPageInfo: Decodable {
    let hasMoreBefore: Bool
    let startCursor: String
    let endCursor: String
}

struct SessionHistoryResponse: Decodable {
    let messages: [SessionHistoryEntry]
    let pageInfo: SessionHistoryPageInfo?
}

// MARK: - Session metadata returned by GET /api/agent/sessions

struct AgentSessionInfo: Identifiable, Decodable, Equatable {
    let id: String
    let title: String
    let isPinned: Bool
    let platform: String?
    let turns: Int
    let totalTokensUsed: Int
    let remainingContextTokens: Int
    let contextBudget: Int
    let groupName: String?
    let groupDescription: String?
    /// Snapshot of the task-instruction template that was default when this
    /// session was first created. Persisted server-side and never changed,
    /// so the composer's "task instructions" chip can display the locked
    /// choice for THIS session even after the user later renames or
    /// replaces their default template in another chat.
    let taskInstructionId: String?
    let taskInstructionHeading: String?
    let lastActiveAt: String

    enum CodingKeys: String, CodingKey {
        case id, title, isPinned, platform, turns
        case totalTokensUsed
        case remainingContextTokens
        case contextBudget
        case groupName
        case groupDescription
        case taskInstructionId
        case taskInstructionHeading
        case lastActiveAt
    }

    init(
        id: String,
        title: String,
        isPinned: Bool,
        platform: String?,
        turns: Int,
        totalTokensUsed: Int,
        remainingContextTokens: Int,
        contextBudget: Int,
        groupName: String?,
        groupDescription: String?,
        taskInstructionId: String?,
        taskInstructionHeading: String?,
        lastActiveAt: String
    ) {
        self.id = id
        self.title = title
        self.isPinned = isPinned
        self.platform = platform
        self.turns = turns
        self.totalTokensUsed = totalTokensUsed
        self.remainingContextTokens = remainingContextTokens
        self.contextBudget = contextBudget
        self.groupName = groupName
        self.groupDescription = groupDescription
        self.taskInstructionId = taskInstructionId
        self.taskInstructionHeading = taskInstructionHeading
        self.lastActiveAt = lastActiveAt
    }

    init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        id = try values.decode(String.self, forKey: .id)
        title = try values.decode(String.self, forKey: .title)
        isPinned = try values.decodeIfPresent(Bool.self, forKey: .isPinned) ?? false
        platform = try values.decodeIfPresent(String.self, forKey: .platform)
        turns = try values.decode(Int.self, forKey: .turns)
        totalTokensUsed = try values.decode(Int.self, forKey: .totalTokensUsed)
        remainingContextTokens = try values.decode(Int.self, forKey: .remainingContextTokens)
        contextBudget = try values.decode(Int.self, forKey: .contextBudget)
        groupName = try values.decodeIfPresent(String.self, forKey: .groupName)
        groupDescription = try values.decodeIfPresent(String.self, forKey: .groupDescription)
        taskInstructionId = try values.decodeIfPresent(String.self, forKey: .taskInstructionId)
        taskInstructionHeading = try values.decodeIfPresent(String.self, forKey: .taskInstructionHeading)
        lastActiveAt = try values.decode(String.self, forKey: .lastActiveAt)
    }

    func updating(title: String? = nil, isPinned: Bool? = nil) -> AgentSessionInfo {
        AgentSessionInfo(
            id: id,
            title: title ?? self.title,
            isPinned: isPinned ?? self.isPinned,
            platform: platform,
            turns: turns,
            totalTokensUsed: totalTokensUsed,
            remainingContextTokens: remainingContextTokens,
            contextBudget: contextBudget,
            groupName: groupName,
            groupDescription: groupDescription,
            taskInstructionId: taskInstructionId,
            taskInstructionHeading: taskInstructionHeading,
            lastActiveAt: lastActiveAt
        )
    }
}

// MARK: - Project group returned by GET /api/agent/groups

struct AgentGroupInfo: Identifiable, Decodable, Hashable {
    var id: String { groupName }
    let groupName: String
    let groupDescription: String?
}

@MainActor
final class AgentThinkingModel: ObservableObject {
    static let shared = AgentThinkingModel()

    @Published var log: String = ""
    @Published var isRunning: Bool = false
    @Published var initialRequest: String = ""
    @Published var agentMessages: [String] = []
    @Published var terminalOutputs: [String] = []
    @Published var webCalls: [String] = []
    @Published var finalResult: String = ""
    @Published var imageRenderingMessages: [String] = []
    @Published var mcpCallMessages: [String] = []
    @Published var elapsedSeconds: Int = 0
    @Published var timeline: [TimelineEntry] = []

    // ── Session picker state ──────────────────────────────────────────────────
    /// Sessions fetched from the backend before the run starts.
    @Published var availableSessions: [AgentSessionInfo] = []
    /// The session the user chose (nil = start a new one).
    @Published var selectedSessionId: String? = nil
    /// Whether the session picker sheet / panel is shown.
    @Published var isShowingSessionPicker: Bool = false
    /// Remaining context tokens for the currently active session.
    @Published var remainingContextTokens: Int = 0
    /// Human-readable name of the current session.
    @Published var currentSessionTitle: String = "New Session"
    /// Compact transcript of the previous turns for a resumed session.
    @Published var sessionHistory: [SessionHistoryEntry] = []

    // ── Project group state ───────────────────────────────────────────────────
    /// All distinct project groups for the subscription.
    @Published var availableGroups: [AgentGroupInfo] = []
    /// The group the user chose to filter the session picker (nil = show all).
    @Published var selectedGroupFilter: String? = nil

    /// Sessions visible in the picker, filtered by `selectedGroupFilter`.
    var filteredSessions: [AgentSessionInfo] {
        guard let filter = selectedGroupFilter else { return availableSessions }
        return availableSessions.filter { $0.groupName == filter }
    }
    // MARK: - Default session (UserDefaults-backed)

    /// UserDefaults key for the stored default session.
    static let defaultSessionStorageKey = "AgentDefaultSessionId"
    /// Sentinel stored in UserDefaults when "New Session" is the default.
    static let newSessionSentinel = "__new_session__"

    /// Read/write the stored default session value.
    /// - `nil`  → no default configured (always show the picker)
    /// - `newSessionSentinel` → always start a new session without showing the picker
    /// - any other string → use that session ID as the default
    static var storedDefaultSessionId: String? {
        get {
            let raw = UserDefaults.standard.string(forKey: defaultSessionStorageKey) ?? ""
            return raw.isEmpty ? nil : raw
        }
        set {
            // Store empty string for nil so @AppStorage(default:"") stays in sync.
            UserDefaults.standard.set(newValue ?? "", forKey: defaultSessionStorageKey)
        }
    }

    private init() {}

    func reset(with initialText: String? = nil) {
        log = ""
        initialRequest = ""
        agentMessages = []
        terminalOutputs = []
        webCalls = []
        finalResult = ""
        imageRenderingMessages = []
        mcpCallMessages = []
        elapsedSeconds = 0
        timeline = []
        availableSessions = []
        selectedSessionId = nil
        isShowingSessionPicker = false
        remainingContextTokens = 0
        currentSessionTitle = "New Session"
        sessionHistory = []

        if let initial = initialText, !initial.isEmpty {
            log = initial
            initialRequest = initial
        }
        isRunning = false
    }

    func append(_ text: String) {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }

        if log.isEmpty {
            log = trimmed
        } else {
            log += "\n\n" + trimmed
        }

        if trimmed.hasPrefix("[terminal ") {
            terminalOutputs.append(trimmed)
            timeline.append(TimelineEntry(kind: .terminalOutput, text: trimmed))
        } else if trimmed.hasPrefix("[web_call") {
            webCalls.append(trimmed)
            timeline.append(TimelineEntry(kind: .webCall, text: trimmed))
        } else {
            agentMessages.append(trimmed)
            timeline.append(TimelineEntry(kind: .agentMessage, text: trimmed))
        }
    }

    func appendWebCall(_ text: String) {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        webCalls.append(trimmed)
        timeline.append(TimelineEntry(kind: .webCall, text: trimmed))

        let logEntry = "[web_call] \(trimmed)"
        if log.isEmpty {
            log = logEntry
        } else {
            log += "\n\n" + logEntry
        }
    }

    func appendFinalResult(_ text: String) {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        finalResult = trimmed
    }

    func appendImageRendering(_ text: String) {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        imageRenderingMessages.append(trimmed)
        timeline.append(TimelineEntry(kind: .imageRendering, text: trimmed))
    }

    func appendMcpCall(_ text: String) {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        mcpCallMessages.append(trimmed)
        timeline.append(TimelineEntry(kind: .mcpCall, text: trimmed))
    }

    // MARK: - Session picker helpers

    /// Fetch the current user's sessions from the backend and update
    /// `availableSessions`. Requires a valid JWT in `SubscriptionManager`.
    func fetchSessions(completion: (@Sendable () -> Void)? = nil) {
        guard let token = SubscriptionManager.shared.jwtToken, !token.isEmpty else {
            completion?()
            return
        }
        let url = APIClient.baseURL.appendingPathComponent("api/agent/sessions")
        var request = URLRequest(url: url)
        request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")

        URLSession.shared.dataTask(with: request) { [weak self] data, _, _ in
            guard let self, let data else {
                DispatchQueue.main.async { completion?() }
                return
            }
            let decoder = JSONDecoder()
            if let sessions = try? decoder.decode([AgentSessionInfo].self, from: data) {
                DispatchQueue.main.async {
                    self.availableSessions = sessions
                    completion?()
                }
            } else {
                DispatchQueue.main.async { completion?() }
            }
        }.resume()
    }

    /// Fetch context info for the given session ID and update the published
    /// `remainingContextTokens` / `currentSessionTitle` properties.
    func fetchContextBudget(for sessionId: String) {
        guard let token = SubscriptionManager.shared.jwtToken, !token.isEmpty else { return }
        let url = APIClient.baseURL
            .appendingPathComponent("api/agent/sessions")
            .appendingPathComponent(sessionId)
            .appendingPathComponent("context")
        var request = URLRequest(url: url)
        request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")

        URLSession.shared.dataTask(with: request) { [weak self] data, _, _ in
            guard let self, let data else { return }
            struct Ctx: Decodable {
                let title: String
                let remainingContextTokens: Int
            }
            if let ctx = try? JSONDecoder().decode(Ctx.self, from: data) {
                DispatchQueue.main.async {
                    self.remainingContextTokens = ctx.remainingContextTokens
                    self.currentSessionTitle = ctx.title
                }
            }
        }.resume()
    }

    /// Fetch distinct project groups for the subscription and update `availableGroups`.
    func fetchGroups() {
        guard let token = SubscriptionManager.shared.jwtToken, !token.isEmpty else { return }
        let url = APIClient.baseURL.appendingPathComponent("api/agent/groups")
        var request = URLRequest(url: url)
        request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")

        URLSession.shared.dataTask(with: request) { [weak self] data, _, _ in
            guard let self, let data else { return }
            struct Response: Decodable { let groups: [AgentGroupInfo] }
            if let body = try? JSONDecoder().decode(Response.self, from: data) {
                DispatchQueue.main.async { self.availableGroups = body.groups }
            }
        }.resume()
    }

    /// Fetch the compact message transcript for a resumed session.
    func fetchSessionHistory(for sessionId: String) {
        guard let token = SubscriptionManager.shared.jwtToken, !token.isEmpty else { return }
        let url = APIClient.baseURL
            .appendingPathComponent("api/agent/sessions")
            .appendingPathComponent(sessionId)
            .appendingPathComponent("messages")
        var request = URLRequest(url: url)
        request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")

        URLSession.shared.dataTask(with: request) { [weak self] data, _, _ in
            guard let self, let data else { return }
            struct Response: Decodable { let messages: [SessionHistoryEntry] }
            if let body = try? JSONDecoder().decode(Response.self, from: data) {
                DispatchQueue.main.async { self.sessionHistory = body.messages }
            }
        }.resume()
    }

    /// Delete a session from the backend and remove it from `availableSessions`.
    func deleteSession(id: String, completion: (@Sendable (Bool) -> Void)? = nil) {
        guard let token = SubscriptionManager.shared.jwtToken, !token.isEmpty else {
            completion?(false)
            return
        }
        let url = APIClient.baseURL
            .appendingPathComponent("api/agent/sessions")
            .appendingPathComponent(id)
        var request = URLRequest(url: url)
        request.httpMethod = "DELETE"
        request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")

        URLSession.shared.dataTask(with: request) { [weak self] _, response, _ in
            let success = (response as? HTTPURLResponse)?.statusCode == 200
            DispatchQueue.main.async {
                if success {
                    ChatReadingStore.shared.removeSession(id)
                    self?.availableSessions.removeAll { $0.id == id }
                    // If the user had this session selected, clear the selection.
                    if self?.selectedSessionId == id {
                        self?.selectedSessionId = nil
                        self?.currentSessionTitle = "New Session"
                        self?.remainingContextTokens = 0
                    }
                }
                completion?(success)
            }
        }.resume()
    }
}
