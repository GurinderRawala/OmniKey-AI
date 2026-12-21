import Foundation

final class APIClient: @unchecked Sendable {
    /// Share configuration detection with onboarding; never log provider credentials.
    private static func selfHostedPort() -> String? {
        SelfHostedBootstrap.configuredDaemonPort().map(String.init)
    }

    static var isSelfHosted: Bool {
        selfHostedPort() != nil
    }

    /// Base URL resolution order:
    /// 1. Check for the self-hosted OmniKey setup in `~/.omnikey/config.json`
    /// 2. Environment variable `OMNIKEY_BACKEND_URL` at runtime
    /// 3. Info.plist key `OMNIKEY_BACKEND_URL` (set by build_release_dmg.sh)
    /// 4. Fallback to local development server at http://localhost:7071
    static var baseURL: URL { resolveBaseURL(selfHostedPort: selfHostedPort()) }

    /// URL and self-hosted mode from one configuration read, so they agree.
    static var backendSelection: BackendSelection {
        let port = selfHostedPort()
        return BackendSelection(baseURL: resolveBaseURL(selfHostedPort: port), isSelfHosted: port != nil)
    }

    private static func resolveBaseURL(selfHostedPort: String?) -> URL {
        if let port = selfHostedPort {
            return URL(string: "http://localhost:\(port)")!
        }
        if let env = ProcessInfo.processInfo.environment["OMNIKEY_BACKEND_URL"], !env.isEmpty,
           let url = URL(string: env)
        {
            return url
        }
        if let plistValue = Bundle.main.object(forInfoDictionaryKey: "OMNIKEY_BACKEND_URL") as? String,
           !plistValue.isEmpty,
           let url = URL(string: plistValue)
        {
            return url
        }
        // Default local backend for development
        return URL(string: "http://localhost:7071")!
    }

    private var enhancePromptURL: URL { APIClient.baseURL.appendingPathComponent("api/feature/enhance") }
    private var enhanceGrammarURL: URL { APIClient.baseURL.appendingPathComponent("api/feature/grammar") }
    private var customTaskURL: URL { APIClient.baseURL.appendingPathComponent("api/feature/custom-task") }
    private var taskTemplatesBaseURL: URL { APIClient.baseURL.appendingPathComponent("api/instructions/templates") }
    private var scheduledJobsBaseURL: URL { APIClient.baseURL.appendingPathComponent("api/scheduled-jobs") }
    private var mcpServersBaseURL: URL { APIClient.baseURL.appendingPathComponent("api/mcp-servers") }

    // MARK: - Shared error helpers

    /// Build a user-facing NSError from a non-success HTTP response,
    /// attempting to surface any backend-provided error message.
    static func makeBackendError(
        statusCode: Int,
        data: Data?
    ) -> NSError {
        var message: String?

        if let data, !data.isEmpty {
            // First try to decode as UTF-8 text; many backends return
            // plain-text error descriptions for non-2xx responses.
            if let text = String(data: data, encoding: .utf8)?.trimmingCharacters(in: .whitespacesAndNewlines),
               !text.isEmpty
            {
                message = text
            }

            // If the body looks like JSON, try to pull a common
            // "message" / "error" field out of it.
            if message == nil,
               let json = try? JSONSerialization.jsonObject(with: data, options: []) as? [String: Any]
            {
                let candidateKeys = ["message", "error", "detail", "title", "description"]
                for key in candidateKeys {
                    if let value = json[key] as? String, !value.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                        message = value.trimmingCharacters(in: .whitespacesAndNewlines)
                        break
                    }
                }
            }
        }

        let fallback = "Server returned status code \(statusCode)"
        let description = (message?.isEmpty == false ? message! : fallback)

        return NSError(
            domain: "APIClient",
            code: statusCode,
            userInfo: [NSLocalizedDescriptionKey: description]
        )
    }

    func getURL(for cmd: String) -> URL? {
        switch cmd {
        case "E":
            return enhancePromptURL
        case "G":
            return enhanceGrammarURL
        case "T":
            return customTaskURL
        default:
            return nil
        }
    }

    func enhance(_ text: String, cmd: String, completion: @escaping @Sendable (Result<String, Error>) -> Void) {
        guard let url = getURL(for: cmd) else {
            completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Unknown command"])))
            return
        }
        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        if let token = SubscriptionManager.shared.jwtToken {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }
        // Request streaming behavior from the backend when available.
        request.setValue("true", forHTTPHeaderField: "x-omnikey-stream")

        let payload: [String: String] = ["text": text]

        do {
            request.httpBody = try JSONSerialization.data(withJSONObject: payload)
        } catch {
            completion(.failure(error))
            return
        }

        sendEnhanceRequest(with: request, allowReauth: true, completion: completion)
    }

    /// Internal helper that performs the enhance/grammar/custom-task
    /// request and, on 401/403, optionally re-activates using the
    /// stored subscription key and retries once.
    private func sendEnhanceRequest(
        with request: URLRequest,
        allowReauth: Bool,
        completion: @escaping @Sendable (Result<String, Error>) -> Void
    ) {
        let handler: @Sendable (Data?, URLResponse?, Error?) -> Void = { [weak self, request, allowReauth] data, response, error in
            Task { @MainActor [weak self, data, response, error] in
                guard let self else { return }

                if let error = error {
                    completion(.failure(error))
                    return
                }

                guard let httpResponse = response as? HTTPURLResponse else {
                    completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Invalid response"])))
                    return
                }

                // Handle auth failures (401/403) with optional re-activation
                if self.handleAuthFailure(
                    statusCode: httpResponse.statusCode,
                    allowReauth: allowReauth,
                    onRetry: {
                        var retriedRequest = request
                        if let token = SubscriptionManager.shared.jwtToken {
                            retriedRequest.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
                        }
                        self.sendEnhanceRequest(with: retriedRequest, allowReauth: false, completion: completion)
                    },
                    completion: completion
                ) {
                    return
                }

                guard (200 ... 299).contains(httpResponse.statusCode) else {
                    let error = APIClient.makeBackendError(statusCode: httpResponse.statusCode, data: data)
                    completion(.failure(error))
                    return
                }

                guard let data = data, !data.isEmpty else {
                    completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "No data received"])))
                    return
                }

                if let enhancedText = String(data: data, encoding: .utf8) {
                    completion(.success(enhancedText))
                    return
                }

                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Could not parse response"])))
            }
        }

        let task = URLSession.shared.dataTask(with: request, completionHandler: handler)
        task.resume()
    }

    /// Internal (not private) with an injectable manager so tests drive the
    /// real helper; production callers use the `.shared` default.
    @discardableResult
    func handleAuthFailure<T>(
        statusCode: Int,
        allowReauth: Bool,
        manager: SubscriptionManager = .shared,
        onRetry: @escaping @Sendable () -> Void,
        completion: @escaping @Sendable (Result<T, Error>) -> Void
    ) -> Bool {
        // Only handle auth-related failures here.
        guard statusCode == 401 || statusCode == 403 else {
            return false
        }

        // If we've already attempted reauth for this request,
        // fall back to the standard unauthorized handling.
        guard allowReauth else {
            handleUnauthorized(statusCode: statusCode, manager: manager, completion: completion)
            return true
        }

        manager.reactivateStoredKeyIfNeeded { outcome in
            switch outcome {
            case .success:
                // We have a fresh JWT; let the caller retry once.
                onRetry()

            case .superseded:
                // The subscription/backend changed mid-request: fail this
                // request without retrying it as, invalidating or expiring
                // the newer subscription.
                completion(.failure(SubscriptionManager.supersededError))

            case .noStoredKey, .expired:
                // No key to re-activate, or server reports the
                // subscription as expired. Notify the app so it can
                // show a purchase link.
                NotificationCenter.default.post(name: .subscriptionExpired, object: nil)
                let error = NSError(
                    domain: "APIClient",
                    code: statusCode,
                    userInfo: [NSLocalizedDescriptionKey: "Subscription expired or missing."]
                )
                completion(.failure(error))

            case .failure:
                // Re-activation failed for a non-expiry reason;
                // treat as a generic unauthorized.
                self.handleUnauthorized(statusCode: statusCode, manager: manager, completion: completion)
            }
        }

        return true
    }

    private func handleUnauthorized<T>(
        statusCode: Int,
        manager: SubscriptionManager,
        completion: @escaping @Sendable (Result<T, Error>) -> Void
    ) {
        manager.invalidateToken()
        NotificationCenter.default.post(name: .subscriptionUnauthorized, object: nil)

        let error = NSError(
            domain: "APIClient",
            code: statusCode,
            userInfo: [NSLocalizedDescriptionKey: "Server returned status code \(statusCode)"]
        )
        completion(.failure(error))
    }

    // MARK: - Task templates

    struct TaskTemplateDTO: Codable, Identifiable {
        let id: String
        let heading: String
        let instructions: String
        let isDefault: Bool
        // Older daemons omit this flag.
        var isBuiltIn: Bool? = nil
    }

    func fetchTaskTemplates(completion: @escaping @Sendable (Result<[TaskTemplateDTO], Error>) -> Void) {
        fetchTaskTemplates(allowReauth: true, completion: completion)
    }

    private func fetchTaskTemplates(
        allowReauth: Bool,
        completion: @escaping @Sendable (Result<[TaskTemplateDTO], Error>) -> Void
    ) {
        var request = URLRequest(url: taskTemplatesBaseURL)
        request.httpMethod = "GET"

        if let token = SubscriptionManager.shared.jwtToken {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }

        let handler: @Sendable (Data?, URLResponse?, Error?) -> Void = { [weak self, allowReauth] data, response, error in
            Task { @MainActor [weak self, data, response, error] in
                guard let self else { return }

                if let error = error {
                    completion(.failure(error))
                    return
                }

                guard let httpResponse = response as? HTTPURLResponse else {
                    completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Invalid response"])))
                    return
                }

                if self.handleAuthFailure(
                    statusCode: httpResponse.statusCode,
                    allowReauth: allowReauth,
                    onRetry: {
                        self.fetchTaskTemplates(allowReauth: false, completion: completion)
                    },
                    completion: completion
                ) {
                    return
                }

                guard (200 ... 299).contains(httpResponse.statusCode) else {
                    let error = APIClient.makeBackendError(statusCode: httpResponse.statusCode, data: data)
                    completion(.failure(error))
                    return
                }

                guard let data = data, !data.isEmpty else {
                    completion(.success([]))
                    return
                }

                do {
                    struct ResponseEnvelope: Codable {
                        let templates: [TaskTemplateDTO]
                    }

                    let decoded = try JSONDecoder().decode(ResponseEnvelope.self, from: data)
                    completion(.success(decoded.templates))
                } catch {
                    completion(.failure(error))
                }
            }
        }

        let task = URLSession.shared.dataTask(with: request, completionHandler: handler)
        task.resume()
    }

    func createTaskTemplate(
        heading: String,
        instructions: String,
        completion: @escaping @Sendable (Result<TaskTemplateDTO, Error>) -> Void
    ) {
        var request = URLRequest(url: taskTemplatesBaseURL)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")

        if let token = SubscriptionManager.shared.jwtToken {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }

        let payload: [String: String] = [
            "heading": heading,
            "instructions": instructions,
        ]

        do {
            request.httpBody = try JSONSerialization.data(withJSONObject: payload)
        } catch {
            completion(.failure(error))
            return
        }

        let task = URLSession.shared.dataTask(with: request) { data, response, error in
            if let error = error {
                completion(.failure(error))
                return
            }

            guard let httpResponse = response as? HTTPURLResponse else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Invalid response"])))
                return
            }

            if !(200 ... 299).contains(httpResponse.statusCode) {
                let error = APIClient.makeBackendError(statusCode: httpResponse.statusCode, data: data)
                completion(.failure(error))
                return
            }

            guard let data = data, !data.isEmpty else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "No data received"])))
                return
            }

            do {
                let decoded = try JSONDecoder().decode(TaskTemplateDTO.self, from: data)
                completion(.success(decoded))
            } catch {
                completion(.failure(error))
            }
        }

        task.resume()
    }

    func updateTaskTemplate(
        id: String,
        heading: String,
        instructions: String,
        completion: @escaping @Sendable (Result<TaskTemplateDTO, Error>) -> Void
    ) {
        let url = taskTemplatesBaseURL.appendingPathComponent(id)
        var request = URLRequest(url: url)
        request.httpMethod = "PUT"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")

        if let token = SubscriptionManager.shared.jwtToken {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }

        let payload: [String: String] = [
            "heading": heading,
            "instructions": instructions,
        ]

        do {
            request.httpBody = try JSONSerialization.data(withJSONObject: payload)
        } catch {
            completion(.failure(error))
            return
        }

        let task = URLSession.shared.dataTask(with: request) { data, response, error in
            if let error = error {
                completion(.failure(error))
                return
            }

            guard let httpResponse = response as? HTTPURLResponse else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Invalid response"])))
                return
            }

            if !(200 ... 299).contains(httpResponse.statusCode) {
                let error = APIClient.makeBackendError(statusCode: httpResponse.statusCode, data: data)
                completion(.failure(error))
                return
            }

            guard let data = data, !data.isEmpty else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "No data received"])))
                return
            }

            do {
                let decoded = try JSONDecoder().decode(TaskTemplateDTO.self, from: data)
                completion(.success(decoded))
            } catch {
                completion(.failure(error))
            }
        }

        task.resume()
    }

    func deleteTaskTemplate(id: String, completion: @escaping @Sendable (Result<Void, Error>) -> Void) {
        let url = taskTemplatesBaseURL.appendingPathComponent(id)
        var request = URLRequest(url: url)
        request.httpMethod = "DELETE"

        if let token = SubscriptionManager.shared.jwtToken {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }

        let task = URLSession.shared.dataTask(with: request) { _, response, error in
            if let error = error {
                completion(.failure(error))
                return
            }

            guard let httpResponse = response as? HTTPURLResponse else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Invalid response"])))
                return
            }

            if !(200 ... 299).contains(httpResponse.statusCode), httpResponse.statusCode != 204 {
                let error = APIClient.makeBackendError(statusCode: httpResponse.statusCode, data: nil)
                completion(.failure(error))
                return
            }

            completion(.success(()))
        }

        task.resume()
    }

    func clearDefaultTaskTemplate(completion: @escaping @Sendable (Result<Void, Error>) -> Void) {
        let url = taskTemplatesBaseURL.appendingPathComponent("clear-default")
        var request = URLRequest(url: url)
        request.httpMethod = "POST"

        if let token = SubscriptionManager.shared.jwtToken {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }

        let task = URLSession.shared.dataTask(with: request) { _, response, error in
            if let error = error {
                completion(.failure(error))
                return
            }

            guard let httpResponse = response as? HTTPURLResponse else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Invalid response"])))
                return
            }

            if !(200 ... 299).contains(httpResponse.statusCode), httpResponse.statusCode != 204 {
                let error = APIClient.makeBackendError(statusCode: httpResponse.statusCode, data: nil)
                completion(.failure(error))
                return
            }

            completion(.success(()))
        }

        task.resume()
    }

    // MARK: - Scheduled Jobs

    struct ScheduledJobDTO: Codable, Identifiable {
        let id: String
        let label: String
        let prompt: String
        let cronExpression: String?
        let runAt: String?
        let isActive: Bool
        let lastRunAt: String?
        let nextRunAt: String?
        let sessionId: String?
        let lastRunSessionId: String?
    }

    func fetchScheduledJobs(completion: @escaping @Sendable (Result<[ScheduledJobDTO], Error>) -> Void) {
        var request = URLRequest(url: scheduledJobsBaseURL)
        request.httpMethod = "GET"
        if let token = SubscriptionManager.shared.jwtToken {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }
        let task = URLSession.shared.dataTask(with: request) { data, response, error in
            if let error = error { completion(.failure(error)); return }
            guard let httpResponse = response as? HTTPURLResponse else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Invalid response"])))
                return
            }
            guard (200...299).contains(httpResponse.statusCode) else {
                completion(.failure(APIClient.makeBackendError(statusCode: httpResponse.statusCode, data: data)))
                return
            }
            guard let data = data, !data.isEmpty else { completion(.success([])); return }
            do {
                struct Envelope: Codable { let jobs: [ScheduledJobDTO] }
                let decoded = try JSONDecoder().decode(Envelope.self, from: data)
                completion(.success(decoded.jobs))
            } catch { completion(.failure(error)) }
        }
        task.resume()
    }

    func createScheduledJob(
        label: String,
        prompt: String,
        cronExpression: String?,
        runAt: String?,
        isActive: Bool = true,
        completion: @escaping @Sendable (Result<ScheduledJobDTO, Error>) -> Void
    ) {
        var request = URLRequest(url: scheduledJobsBaseURL)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        if let token = SubscriptionManager.shared.jwtToken {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }
        var payload: [String: Any] = ["label": label, "prompt": prompt, "isActive": isActive]
        if let cron = cronExpression { payload["cronExpression"] = cron }
        if let runAt = runAt { payload["runAt"] = runAt }
        guard let body = try? JSONSerialization.data(withJSONObject: payload) else {
            completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Serialization error"])))
            return
        }
        request.httpBody = body
        let task = URLSession.shared.dataTask(with: request) { data, response, error in
            if let error = error { completion(.failure(error)); return }
            guard let httpResponse = response as? HTTPURLResponse else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Invalid response"])))
                return
            }
            guard (200...299).contains(httpResponse.statusCode) else {
                completion(.failure(APIClient.makeBackendError(statusCode: httpResponse.statusCode, data: data)))
                return
            }
            guard let data = data, !data.isEmpty else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "No data"])))
                return
            }
            do { completion(.success(try JSONDecoder().decode(ScheduledJobDTO.self, from: data))) }
            catch { completion(.failure(error)) }
        }
        task.resume()
    }

    func updateScheduledJob(
        id: String,
        label: String,
        prompt: String,
        cronExpression: String?,
        runAt: String?,
        isActive: Bool? = nil,
        completion: @escaping @Sendable (Result<ScheduledJobDTO, Error>) -> Void
    ) {
        let url = scheduledJobsBaseURL.appendingPathComponent(id)
        var request = URLRequest(url: url)
        request.httpMethod = "PUT"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        if let token = SubscriptionManager.shared.jwtToken {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }
        var payload: [String: Any] = ["label": label, "prompt": prompt]
        if let cron = cronExpression { payload["cronExpression"] = cron }
        if let runAt = runAt { payload["runAt"] = runAt }
        if let isActive = isActive { payload["isActive"] = isActive }
        guard let body = try? JSONSerialization.data(withJSONObject: payload) else {
            completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Serialization error"])))
            return
        }
        request.httpBody = body
        let task = URLSession.shared.dataTask(with: request) { data, response, error in
            if let error = error { completion(.failure(error)); return }
            guard let httpResponse = response as? HTTPURLResponse else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Invalid response"])))
                return
            }
            guard (200...299).contains(httpResponse.statusCode) else {
                completion(.failure(APIClient.makeBackendError(statusCode: httpResponse.statusCode, data: data)))
                return
            }
            guard let data = data, !data.isEmpty else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "No data"])))
                return
            }
            do { completion(.success(try JSONDecoder().decode(ScheduledJobDTO.self, from: data))) }
            catch { completion(.failure(error)) }
        }
        task.resume()
    }

    func deleteScheduledJob(id: String, completion: @escaping @Sendable (Result<Void, Error>) -> Void) {
        let url = scheduledJobsBaseURL.appendingPathComponent(id)
        var request = URLRequest(url: url)
        request.httpMethod = "DELETE"
        if let token = SubscriptionManager.shared.jwtToken {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }
        let task = URLSession.shared.dataTask(with: request) { _, response, error in
            if let error = error { completion(.failure(error)); return }
            guard let httpResponse = response as? HTTPURLResponse else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Invalid response"])))
                return
            }
            if (200...299).contains(httpResponse.statusCode) || httpResponse.statusCode == 204 {
                completion(.success(()))
            } else {
                completion(.failure(APIClient.makeBackendError(statusCode: httpResponse.statusCode, data: nil)))
            }
        }
        task.resume()
    }

    func runScheduledJobNow(id: String, completion: @escaping @Sendable (Result<ScheduledJobDTO, Error>) -> Void) {
        let url = scheduledJobsBaseURL.appendingPathComponent("\(id)/run-now")
        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        if let token = SubscriptionManager.shared.jwtToken {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }
        let task = URLSession.shared.dataTask(with: request) { data, response, error in
            if let error = error { completion(.failure(error)); return }
            guard let httpResponse = response as? HTTPURLResponse else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Invalid response"])))
                return
            }
            guard (200...299).contains(httpResponse.statusCode) else {
                completion(.failure(APIClient.makeBackendError(statusCode: httpResponse.statusCode, data: data)))
                return
            }
            guard let data = data, !data.isEmpty else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "No data"])))
                return
            }
            do { completion(.success(try JSONDecoder().decode(ScheduledJobDTO.self, from: data))) }
            catch { completion(.failure(error)) }
        }
        task.resume()
    }

    func setDefaultTaskTemplate(id: String, completion: @escaping @Sendable (Result<TaskTemplateDTO, Error>) -> Void) {
        let url = taskTemplatesBaseURL.appendingPathComponent("\(id)/set-default")
        var request = URLRequest(url: url)
        request.httpMethod = "POST"

        if let token = SubscriptionManager.shared.jwtToken {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }

        let task = URLSession.shared.dataTask(with: request) { data, response, error in
            if let error = error {
                completion(.failure(error))
                return
            }

            guard let httpResponse = response as? HTTPURLResponse else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Invalid response"])))
                return
            }

            if !(200 ... 299).contains(httpResponse.statusCode) {
                let error = APIClient.makeBackendError(statusCode: httpResponse.statusCode, data: data)
                completion(.failure(error))
                return
            }

            guard let data = data, !data.isEmpty else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "No data received"])))
                return
            }

            do {
                let decoded = try JSONDecoder().decode(TaskTemplateDTO.self, from: data)
                completion(.success(decoded))
            } catch {
                completion(.failure(error))
            }
        }

        task.resume()
    }

    // MARK: - MCP Servers

    struct MCPServerDTO: Codable, Identifiable {
        let id: String
        let name: String
        let description: String?
        let transport: String
        let command: String?
        let args: [String]
        let env: [String: String]
        let url: String?
        let headers: [String: String]
        let isEnabled: Bool
        let lastConnectedAt: String?
        let lastError: String?
    }

    struct MCPServerInput {
        let name: String
        let description: String?
        let transport: String
        let command: String?
        let args: [String]
        let env: [String: String]
        let url: String?
        let headers: [String: String]
        let isEnabled: Bool
    }

    struct MCPServerPatch {
        var name: String? = nil
        var description: String? = nil
        var transport: String? = nil
        var command: String? = nil
        var args: [String]? = nil
        var env: [String: String]? = nil
        var url: String? = nil
        var headers: [String: String]? = nil
        var isEnabled: Bool? = nil
    }

    private func mcpInputPayload(_ input: MCPServerInput, includeNulls: Bool = false) -> [String: Any] {
        var payload: [String: Any] = [
            "name": input.name,
            "transport": input.transport,
            "isEnabled": input.isEnabled,
            "args": input.args,
            "env": input.env,
            "headers": input.headers,
        ]
        if let desc = input.description {
            payload["description"] = desc
        } else if includeNulls {
            payload["description"] = NSNull()
        }
        if let cmd = input.command {
            payload["command"] = cmd
        } else if includeNulls {
            payload["command"] = NSNull()
        }
        if let url = input.url {
            payload["url"] = url
        } else if includeNulls {
            payload["url"] = NSNull()
        }
        return payload
    }

    private func mcpPatchPayload(_ patch: MCPServerPatch) -> [String: Any] {
        var payload: [String: Any] = [:]
        if let v = patch.name { payload["name"] = v }
        if let v = patch.description { payload["description"] = v }
        if let v = patch.transport { payload["transport"] = v }
        if let v = patch.command { payload["command"] = v }
        if let v = patch.args { payload["args"] = v }
        if let v = patch.env { payload["env"] = v }
        if let v = patch.url { payload["url"] = v }
        if let v = patch.headers { payload["headers"] = v }
        if let v = patch.isEnabled { payload["isEnabled"] = v }
        return payload
    }

    func fetchMCPServers(completion: @escaping @Sendable (Result<[MCPServerDTO], Error>) -> Void) {
        var request = URLRequest(url: mcpServersBaseURL)
        request.httpMethod = "GET"
        if let token = SubscriptionManager.shared.jwtToken {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }
        let task = URLSession.shared.dataTask(with: request) { data, response, error in
            if let error = error { completion(.failure(error)); return }
            guard let httpResponse = response as? HTTPURLResponse else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Invalid response"])))
                return
            }
            guard (200...299).contains(httpResponse.statusCode) else {
                completion(.failure(APIClient.makeBackendError(statusCode: httpResponse.statusCode, data: data)))
                return
            }
            guard let data = data, !data.isEmpty else { completion(.success([])); return }
            do {
                struct Envelope: Codable { let servers: [MCPServerDTO] }
                let decoded = try JSONDecoder().decode(Envelope.self, from: data)
                completion(.success(decoded.servers))
            } catch { completion(.failure(error)) }
        }
        task.resume()
    }

    func createMCPServer(
        input: MCPServerInput,
        completion: @escaping @Sendable (Result<MCPServerDTO, Error>) -> Void
    ) {
        var request = URLRequest(url: mcpServersBaseURL)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        if let token = SubscriptionManager.shared.jwtToken {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }
        guard let body = try? JSONSerialization.data(withJSONObject: mcpInputPayload(input)) else {
            completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Serialization error"])))
            return
        }
        request.httpBody = body
        let task = URLSession.shared.dataTask(with: request) { data, response, error in
            self.handleMCPResponse(data: data, response: response, error: error, completion: completion)
        }
        task.resume()
    }

    func updateMCPServer(
        id: String,
        input: MCPServerInput,
        completion: @escaping @Sendable (Result<MCPServerDTO, Error>) -> Void
    ) {
        let url = mcpServersBaseURL.appendingPathComponent(id)
        var request = URLRequest(url: url)
        request.httpMethod = "PATCH"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        if let token = SubscriptionManager.shared.jwtToken {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }
        guard let body = try? JSONSerialization.data(withJSONObject: mcpInputPayload(input, includeNulls: true)) else {
            completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Serialization error"])))
            return
        }
        request.httpBody = body
        let task = URLSession.shared.dataTask(with: request) { data, response, error in
            self.handleMCPResponse(data: data, response: response, error: error, completion: completion)
        }
        task.resume()
    }

    func patchMCPServer(
        id: String,
        patch: MCPServerPatch,
        completion: @escaping @Sendable (Result<MCPServerDTO, Error>) -> Void
    ) {
        let url = mcpServersBaseURL.appendingPathComponent(id)
        var request = URLRequest(url: url)
        request.httpMethod = "PATCH"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        if let token = SubscriptionManager.shared.jwtToken {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }
        guard let body = try? JSONSerialization.data(withJSONObject: mcpPatchPayload(patch)) else {
            completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Serialization error"])))
            return
        }
        request.httpBody = body
        let task = URLSession.shared.dataTask(with: request) { data, response, error in
            self.handleMCPResponse(data: data, response: response, error: error, completion: completion)
        }
        task.resume()
    }

    func deleteMCPServer(id: String, completion: @escaping @Sendable (Result<Void, Error>) -> Void) {
        let url = mcpServersBaseURL.appendingPathComponent(id)
        var request = URLRequest(url: url)
        request.httpMethod = "DELETE"
        if let token = SubscriptionManager.shared.jwtToken {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }
        let task = URLSession.shared.dataTask(with: request) { _, response, error in
            if let error = error { completion(.failure(error)); return }
            guard let httpResponse = response as? HTTPURLResponse else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Invalid response"])))
                return
            }
            if (200...299).contains(httpResponse.statusCode) || httpResponse.statusCode == 204 {
                completion(.success(()))
            } else {
                completion(.failure(APIClient.makeBackendError(statusCode: httpResponse.statusCode, data: nil)))
            }
        }
        task.resume()
    }

    private func handleMCPResponse(
        data: Data?,
        response: URLResponse?,
        error: Error?,
        completion: @escaping @Sendable (Result<MCPServerDTO, Error>) -> Void
    ) {
        if let error = error { completion(.failure(error)); return }
        guard let httpResponse = response as? HTTPURLResponse else {
            completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Invalid response"])))
            return
        }
        guard (200...299).contains(httpResponse.statusCode) else {
            completion(.failure(APIClient.makeBackendError(statusCode: httpResponse.statusCode, data: data)))
            return
        }
        guard let data = data, !data.isEmpty else {
            completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "No data"])))
            return
        }
        do { completion(.success(try JSONDecoder().decode(MCPServerDTO.self, from: data))) }
        catch { completion(.failure(error)) }
    }

    // MARK: - AI Providers

    private var aiProvidersBaseURL: URL { APIClient.baseURL.appendingPathComponent("api/providers") }

    struct AgentModelOptionDTO: Codable, Identifiable, Equatable {
        let id: String
        let label: String
    }

    struct AIProviderDTO: Codable, Identifiable {
        let provider: String
        let isConfigured: Bool
        let apiKeyMasked: String?
        let baseUrl: String?
        let responsesApiEnabled: Bool?
        let supportsResponsesApiToggle: Bool?
        /// Agent model selected for this provider in the DB-backed agent settings.
        let model: String?
        let modelOptions: [AgentModelOptionDTO]?
        let supportsModelSelection: Bool?
        let supportsCustomModel: Bool?

        var id: String { provider }
    }

    struct AIProviderListResponse {
        let providers: [AIProviderDTO]
        let activeProvider: String
        let activeModel: String?
        let modelOptions: [AgentModelOptionDTO]
        let supportsCustomModel: Bool
        let runtimeProvider: String?
    }

    struct AIProviderInput {
        let apiKey: String
        let baseUrl: String?
        let responsesApiEnabled: Bool?
    }

    struct AIProviderMutationResponse: Codable {
        let provider: String
        let isConfigured: Bool?
        let apiKeyMasked: String?
        let baseUrl: String?
        let responsesApiEnabled: Bool?
        let supportsResponsesApiToggle: Bool?
        let activeProvider: String?
        let activeModel: String?
        let model: String?
        let modelOptions: [AgentModelOptionDTO]?
        let supportsCustomModel: Bool?
        let restartScheduled: Bool?
        let message: String?
    }

    func fetchAIProviders(completion: @escaping @Sendable (Result<AIProviderListResponse, Error>) -> Void) {
        var request = URLRequest(url: aiProvidersBaseURL)
        request.httpMethod = "GET"
        if let token = SubscriptionManager.shared.jwtToken {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }
        let task = URLSession.shared.dataTask(with: request) { data, response, error in
            if let error = error { completion(.failure(error)); return }
            guard let httpResponse = response as? HTTPURLResponse else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Invalid response"])))
                return
            }
            guard (200...299).contains(httpResponse.statusCode) else {
                completion(.failure(APIClient.makeBackendError(statusCode: httpResponse.statusCode, data: data)))
                return
            }
            guard let data = data, !data.isEmpty else {
                completion(.success(AIProviderListResponse(providers: [], activeProvider: "openai", activeModel: nil, modelOptions: [], supportsCustomModel: true, runtimeProvider: nil)))
                return
            }
            do {
                struct Envelope: Codable {
                    let providers: [AIProviderDTO]
                    let activeProvider: String
                    let activeModel: String?
                    let modelOptions: [AgentModelOptionDTO]?
                    let supportsCustomModel: Bool?
                    let runtimeProvider: String?
                }
                let decoded = try JSONDecoder().decode(Envelope.self, from: data)
                completion(.success(AIProviderListResponse(
                    providers: decoded.providers,
                    activeProvider: decoded.activeProvider,
                    activeModel: decoded.activeModel,
                    modelOptions: decoded.modelOptions ?? [],
                    supportsCustomModel: decoded.supportsCustomModel ?? true,
                    runtimeProvider: decoded.runtimeProvider
                )))
            } catch { completion(.failure(error)) }
        }
        task.resume()
    }

    func saveAIProviderKey(
        provider: String,
        input: AIProviderInput,
        completion: @escaping @Sendable (Result<AIProviderMutationResponse, Error>) -> Void
    ) {
        let url = aiProvidersBaseURL.appendingPathComponent(provider)
        var request = URLRequest(url: url)
        request.httpMethod = "PUT"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        if let token = SubscriptionManager.shared.jwtToken {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }
        var payload: [String: Any] = ["apiKey": input.apiKey]
        if let baseUrl = input.baseUrl, !baseUrl.isEmpty {
            payload["baseUrl"] = baseUrl
        } else {
            payload["baseUrl"] = NSNull()
        }
        if let responsesApiEnabled = input.responsesApiEnabled {
            payload["responsesApiEnabled"] = responsesApiEnabled
        }
        guard let body = try? JSONSerialization.data(withJSONObject: payload) else {
            completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Serialization error"])))
            return
        }
        request.httpBody = body
        let task = URLSession.shared.dataTask(with: request) { data, response, error in
            self.handleAIProviderMutationResponse(data: data, response: response, error: error, completion: completion)
        }
        task.resume()
    }

    func deleteAIProviderKey(
        provider: String,
        completion: @escaping @Sendable (Result<Void, Error>) -> Void
    ) {
        let url = aiProvidersBaseURL.appendingPathComponent(provider)
        var request = URLRequest(url: url)
        request.httpMethod = "DELETE"
        if let token = SubscriptionManager.shared.jwtToken {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }
        let task = URLSession.shared.dataTask(with: request) { _, response, error in
            if let error = error { completion(.failure(error)); return }
            guard let httpResponse = response as? HTTPURLResponse else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Invalid response"])))
                return
            }
            if (200...299).contains(httpResponse.statusCode) || httpResponse.statusCode == 204 {
                completion(.success(()))
            } else {
                completion(.failure(APIClient.makeBackendError(statusCode: httpResponse.statusCode, data: nil)))
            }
        }
        task.resume()
    }

    func activateAIProvider(
        provider: String,
        completion: @escaping @Sendable (Result<AIProviderMutationResponse, Error>) -> Void
    ) {
        let url = aiProvidersBaseURL.appendingPathComponent(provider).appendingPathComponent("activate")
        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        if let token = SubscriptionManager.shared.jwtToken {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }
        let task = URLSession.shared.dataTask(with: request) { data, response, error in
            self.handleAIProviderMutationResponse(data: data, response: response, error: error, completion: completion)
        }
        task.resume()
    }

    func updateProviderModel(
        provider: String,
        model: String,
        completion: @escaping @Sendable (Result<AIProviderMutationResponse, Error>) -> Void
    ) {
        let url = aiProvidersBaseURL.appendingPathComponent(provider).appendingPathComponent("model")
        var request = URLRequest(url: url)
        request.httpMethod = "PATCH"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        if let token = SubscriptionManager.shared.jwtToken {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }
        guard let body = try? JSONSerialization.data(withJSONObject: ["model": model]) else {
            completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Serialization error"])))
            return
        }
        request.httpBody = body
        let task = URLSession.shared.dataTask(with: request) { data, response, error in
            self.handleAIProviderMutationResponse(data: data, response: response, error: error, completion: completion)
        }
        task.resume()
    }

    private func handleAIProviderMutationResponse(
        data: Data?,
        response: URLResponse?,
        error: Error?,
        completion: @escaping @Sendable (Result<AIProviderMutationResponse, Error>) -> Void
    ) {
        if let error = error { completion(.failure(error)); return }
        guard let httpResponse = response as? HTTPURLResponse else {
            completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Invalid response"])))
            return
        }
        guard (200...299).contains(httpResponse.statusCode) else {
            completion(.failure(APIClient.makeBackendError(statusCode: httpResponse.statusCode, data: data)))
            return
        }
        guard let data = data, !data.isEmpty else {
            completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "No data"])))
            return
        }
        do { completion(.success(try JSONDecoder().decode(AIProviderMutationResponse.self, from: data))) }
        catch { completion(.failure(error)) }
    }

    // MARK: - Agent Access (terminal / web search / browser access)

    private var appSettingsBaseURL: URL { APIClient.baseURL.appendingPathComponent("api/app-settings") }

    /// Terminal access mode, mirroring the backend's TerminalAccessMode type.
    /// Persisted in the DB-backed agent settings row.
    enum TerminalAccessMode: String, Codable, CaseIterable, Identifiable {
        case full
        case limited
        var id: String { rawValue }
    }

    /// Snapshot returned by GET /api/app-settings.
    struct AppSettingsResponse: Codable {
        let terminalAccess: TerminalAccessMode
        let webSearchEnabled: Bool
        let browserAccessEnabled: Bool
        let usageRecordingEnabled: Bool
        let browserDebugBrowserName: String?
        let browserDebugPort: Int?
        let browserAccessMethod: String?
        let browserJavascriptEventBrowsers: [String]?
        let grammarEnhancementModel: String?
        /// Absent on older backends: treated as enabled.
        let diffViewEnabled: Bool?
    }

    /// Server response shape for the GET endpoint. The "runtime" object is
    /// available but currently unused in the UI; kept here as a CodingKey
    /// so it does not surface as a JSON-decode error.
    private struct AppSettingsEnvelope: Codable {
        let terminalAccess: TerminalAccessMode
        let webSearchEnabled: Bool
        let browserAccessEnabled: Bool
        let usageRecordingEnabled: Bool
        let browserDebugBrowserName: String?
        let browserDebugPort: Int?
        let browserAccessMethod: String?
        let browserJavascriptEventBrowsers: [String]?
        let grammarEnhancementModel: String?
        /// Absent on older backends: treated as enabled.
        let diffViewEnabled: Bool?
    }

    /// Response from the PATCH endpoint and the browser-access POST endpoint.
    struct AppSettingsMutationResponse: Codable {
        let terminalAccess: TerminalAccessMode
        let webSearchEnabled: Bool
        let browserAccessEnabled: Bool
        let usageRecordingEnabled: Bool?
        let grammarEnhancementModel: String?
        let diffViewEnabled: Bool?
        let restartScheduled: Bool?
        let message: String?
    }

    /// Response from POST /api/app-settings/browser-access.
    struct BrowserAccessMutationResponse: Codable {
        let browserAccessEnabled: Bool
        let launched: Bool?
        let message: String?
        let restartScheduled: Bool?
    }

    /// `auth` pins backend URL and token to one identity snapshot, so the
    /// caller can attribute the reply to exactly that identity.
    func fetchAppSettings(
        auth: SubscriptionAuthSnapshot = SubscriptionManager.shared.authSnapshot(),
        completion: @escaping @Sendable (Result<AppSettingsResponse, Error>) -> Void
    ) {
        var request = URLRequest(url: auth.baseURL.appendingPathComponent("api/app-settings"))
        request.httpMethod = "GET"
        if let token = auth.token {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }
        let task = URLSession.shared.dataTask(with: request) { data, response, error in
            if let error = error { completion(.failure(error)); return }
            guard let httpResponse = response as? HTTPURLResponse else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Invalid response"])))
                return
            }
            guard (200...299).contains(httpResponse.statusCode) else {
                completion(.failure(APIClient.makeBackendError(statusCode: httpResponse.statusCode, data: data)))
                return
            }
            guard let data = data, !data.isEmpty else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "No data"])))
                return
            }
            do {
                let decoded = try JSONDecoder().decode(AppSettingsEnvelope.self, from: data)
                completion(.success(AppSettingsResponse(
                    terminalAccess: decoded.terminalAccess,
                    webSearchEnabled: decoded.webSearchEnabled,
                    browserAccessEnabled: decoded.browserAccessEnabled,
                    usageRecordingEnabled: decoded.usageRecordingEnabled,
                    browserDebugBrowserName: decoded.browserDebugBrowserName,
                    browserDebugPort: decoded.browserDebugPort,
                    browserAccessMethod: decoded.browserAccessMethod,
                    browserJavascriptEventBrowsers: decoded.browserJavascriptEventBrowsers,
                    grammarEnhancementModel: decoded.grammarEnhancementModel,
                    diffViewEnabled: decoded.diffViewEnabled
                )))
            } catch { completion(.failure(error)) }
        }
        task.resume()
    }

    /// Partial update of the simple settings (terminal access and web search).
    /// Each parameter is independently nullable; pass nil to leave that value
    /// untouched. The backend rejects an empty payload with 400.
    func updateAppSettings(
        terminalAccess: TerminalAccessMode?,
        webSearchEnabled: Bool?,
        usageRecordingEnabled: Bool? = nil,
        diffViewEnabled: Bool? = nil,
        auth: SubscriptionAuthSnapshot = SubscriptionManager.shared.authSnapshot(),
        completion: @escaping @Sendable (Result<AppSettingsMutationResponse, Error>) -> Void
    ) {
        var request = URLRequest(url: auth.baseURL.appendingPathComponent("api/app-settings"))
        request.httpMethod = "PATCH"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        if let token = auth.token {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }
        var payload: [String: Any] = [:]
        if let mode = terminalAccess { payload["terminalAccess"] = mode.rawValue }
        if let webSearch = webSearchEnabled { payload["webSearchEnabled"] = webSearch }
        if let usageRecording = usageRecordingEnabled { payload["usageRecordingEnabled"] = usageRecording }
        if let diffView = diffViewEnabled { payload["diffViewEnabled"] = diffView }
        guard !payload.isEmpty,
              let body = try? JSONSerialization.data(withJSONObject: payload) else {
            completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Nothing to update"])))
            return
        }
        request.httpBody = body
        let task = URLSession.shared.dataTask(with: request) { data, response, error in
            if let error = error { completion(.failure(error)); return }
            guard let httpResponse = response as? HTTPURLResponse else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Invalid response"])))
                return
            }
            guard (200...299).contains(httpResponse.statusCode) else {
                completion(.failure(APIClient.makeBackendError(statusCode: httpResponse.statusCode, data: data)))
                return
            }
            guard let data = data, !data.isEmpty else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "No data"])))
                return
            }
            do { completion(.success(try JSONDecoder().decode(AppSettingsMutationResponse.self, from: data))) }
            catch { completion(.failure(error)) }
        }
        task.resume()
    }

    /// Sets the optional model used by the grammar and prompt-enhancement
    /// shortcuts. Passing nil clears the override and restores the backend's
    /// provider-specific helper model.
    func updateGrammarEnhancementModel(
        _ model: String?,
        completion: @escaping @Sendable (Result<AppSettingsMutationResponse, Error>) -> Void
    ) {
        var request = URLRequest(url: appSettingsBaseURL)
        request.httpMethod = "PATCH"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        if let token = SubscriptionManager.shared.jwtToken {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }
        let payload: [String: Any] = ["grammarEnhancementModel": model ?? NSNull()]
        do {
            request.httpBody = try JSONSerialization.data(withJSONObject: payload)
        } catch {
            completion(.failure(error))
            return
        }
        let task = URLSession.shared.dataTask(with: request) { data, response, error in
            if let error = error { completion(.failure(error)); return }
            guard let httpResponse = response as? HTTPURLResponse else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Invalid response"])))
                return
            }
            guard (200...299).contains(httpResponse.statusCode) else {
                completion(.failure(APIClient.makeBackendError(statusCode: httpResponse.statusCode, data: data)))
                return
            }
            guard let data = data, !data.isEmpty else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "No data"])))
                return
            }
            do { completion(.success(try JSONDecoder().decode(AppSettingsMutationResponse.self, from: data))) }
            catch { completion(.failure(error)) }
        }
        task.resume()
    }

    // MARK: - Usage metrics

    private var usageBaseURL: URL { APIClient.baseURL.appendingPathComponent("api/usage") }

    /// Token counters for the selected range. Cost fields were removed from
    /// `GET /api/usage` along with the price override, so the usage tab reports
    /// only figures derived directly from recorded token counts.
    struct UsageTotalsDTO: Codable {
        let promptTokens: Int
        let completionTokens: Int
        let totalTokens: Int
        let requests: Int
        // Optional for older backends: absent data is not a confirmed zero.
        var cachedPromptTokens: Int? = nil
        var cacheWritePromptTokens: Int? = nil
        var uncachedPromptTokens: Int? = nil
        var reasoningTokens: Int? = nil
        var unavailableUsageRequests: Int? = nil
    }

    struct UsageBucketDTO: Codable, Identifiable {
        let key: String
        let label: String
        let promptTokens: Int
        let completionTokens: Int
        let totalTokens: Int
        let requests: Int

        var id: String { key }
        // Optional for older backends: absent data is not a confirmed zero.
        var cachedPromptTokens: Int? = nil
        var cacheWritePromptTokens: Int? = nil
        var uncachedPromptTokens: Int? = nil
        var reasoningTokens: Int? = nil
        var unavailableUsageRequests: Int? = nil
    }

    struct UsageRangeDTO: Codable {
        let label: String
        let from: String?
        let to: String
        let days: Int
    }

    struct UsageProviderDTO: Codable {
        let provider: String
        let providerLabel: String
    }

    struct UsageEstimatesDTO: Codable {
        let averageDailyTokens: Double
    }

    struct UsageSessionDTO: Codable, Identifiable {
        let id: String
        let title: String
        let turns: Int
        let totalTokens: Int
        let lastActiveAt: String
        // Optional for older backends: absent data is not a confirmed zero.
        var cachedPromptTokens: Int? = nil
        var cacheWritePromptTokens: Int? = nil
        var uncachedPromptTokens: Int? = nil
        var reasoningTokens: Int? = nil
        var unavailableUsageRequests: Int? = nil
    }

    struct UsageMetricsResponse: Codable {
        let recordingEnabled: Bool
        let generatedAt: String
        let range: UsageRangeDTO
        let provider: UsageProviderDTO
        let totals: UsageTotalsDTO
        let estimates: UsageEstimatesDTO
        let byProvider: [UsageBucketDTO]
        let byModel: [UsageBucketDTO]
        let daily: [UsageBucketDTO]
        let recentSessions: [UsageSessionDTO]
    }

    func fetchUsageMetrics(
        range: String,
        provider: String? = nil,
        completion: @escaping @Sendable (Result<UsageMetricsResponse, Error>) -> Void
    ) {
        var components = URLComponents(url: usageBaseURL, resolvingAgainstBaseURL: false)
        var queryItems = [
            URLQueryItem(name: "range", value: range),
            URLQueryItem(name: "timeZone", value: TimeZone.current.identifier),
        ]
        if let provider, provider != "all" {
            queryItems.append(URLQueryItem(name: "provider", value: provider))
        }
        components?.queryItems = queryItems
        guard let url = components?.url else {
            completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Invalid usage URL"])))
            return
        }
        var request = URLRequest(url: url)
        request.httpMethod = "GET"
        if let token = SubscriptionManager.shared.jwtToken {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }
        let task = URLSession.shared.dataTask(with: request) { data, response, error in
            if let error = error { completion(.failure(error)); return }
            guard let httpResponse = response as? HTTPURLResponse else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Invalid response"])))
                return
            }
            guard (200...299).contains(httpResponse.statusCode) else {
                completion(.failure(APIClient.makeBackendError(statusCode: httpResponse.statusCode, data: data)))
                return
            }
            guard let data = data, !data.isEmpty else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "No data"])))
                return
            }
            do { completion(.success(try JSONDecoder().decode(UsageMetricsResponse.self, from: data))) }
            catch { completion(.failure(error)) }
        }
        task.resume()
    }

    /// Toggle authenticated browser session access. Native setup enables it
    /// through the parameterized CLI; this endpoint disables it and removes
    /// the macOS debug-profile LaunchAgent.
    func setBrowserAccessEnabled(
        _ enabled: Bool,
        completion: @escaping @Sendable (Result<BrowserAccessMutationResponse, Error>) -> Void
    ) {
        let url = appSettingsBaseURL.appendingPathComponent("browser-access")
        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        if let token = SubscriptionManager.shared.jwtToken {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }
        guard let body = try? JSONSerialization.data(withJSONObject: ["enabled": enabled]) else {
            completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Serialization error"])))
            return
        }
        request.httpBody = body
        let task = URLSession.shared.dataTask(with: request) { data, response, error in
            if let error = error { completion(.failure(error)); return }
            guard let httpResponse = response as? HTTPURLResponse else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "Invalid response"])))
                return
            }
            guard (200...299).contains(httpResponse.statusCode) else {
                completion(.failure(APIClient.makeBackendError(statusCode: httpResponse.statusCode, data: data)))
                return
            }
            guard let data = data, !data.isEmpty else {
                completion(.failure(NSError(domain: "APIClient", code: -1, userInfo: [NSLocalizedDescriptionKey: "No data"])))
                return
            }
            do { completion(.success(try JSONDecoder().decode(BrowserAccessMutationResponse.self, from: data))) }
            catch { completion(.failure(error)) }
        }
        task.resume()
    }

}
