import XCTest
@testable import OmniKeyAI

final class UsageMetricsTests: XCTestCase {
    func testLegacyTotalsKeepMissingCacheDistinctFromZero() throws {
        let json = #"{"promptTokens":100,"completionTokens":70,"totalTokens":170,"requests":1}"#
        let totals = try JSONDecoder().decode(APIClient.UsageTotalsDTO.self, from: Data(json.utf8))
        XCTAssertNil(totals.cachedPromptTokens)
        XCTAssertNil(totals.cacheWritePromptTokens)
        XCTAssertNil(totals.uncachedPromptTokens)
        XCTAssertNil(totals.reasoningTokens)
        XCTAssertEqual(totals.totalTokens, 170)
    }

    func testCacheAndReasoningAreDecodedWithoutInflatingTotals() throws {
        let json = #"{"promptTokens":100,"completionTokens":70,"totalTokens":170,"requests":1,"cachedPromptTokens":60,"cacheWritePromptTokens":20,"uncachedPromptTokens":20,"reasoningTokens":50,"unavailableUsageRequests":0}"#
        let totals = try JSONDecoder().decode(APIClient.UsageTotalsDTO.self, from: Data(json.utf8))
        XCTAssertEqual(totals.cachedPromptTokens, 60)
        XCTAssertEqual(totals.cacheWritePromptTokens, 20)
        XCTAssertEqual(totals.uncachedPromptTokens, 20)
        XCTAssertEqual(totals.reasoningTokens, 50)
        XCTAssertEqual(totals.unavailableUsageRequests, 0)
        XCTAssertEqual(totals.totalTokens, 170)
    }

    func testBucketsAndSessionsSupportOldAndNewBackends() throws {
        let bucket = try JSONDecoder().decode(APIClient.UsageBucketDTO.self, from: Data(
            #"{"key":"model","label":"Model","promptTokens":100,"completionTokens":70,"totalTokens":170,"requests":1,"cachedPromptTokens":0}"#.utf8))
        XCTAssertEqual(bucket.cachedPromptTokens, 0)
        XCTAssertNil(bucket.reasoningTokens)
        let session = try JSONDecoder().decode(APIClient.UsageSessionDTO.self, from: Data(
            #"{"id":"s","title":"Session","turns":1,"totalTokens":170,"lastActiveAt":"2026-12-05T00:00:00Z"}"#.utf8))
        XCTAssertNil(session.cachedPromptTokens)
        XCTAssertEqual(session.totalTokens, 170)
    }
}
