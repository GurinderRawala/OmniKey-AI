import Foundation

enum SQLTemplate {
    static let template = TaskTemplate(
        name: "Write a SQL query",
        content: """
        Write a read-only SQL query for the selected request. Use the dialect and schema below or those supplied in the selection. If @omnikeyai appears, use the tagged request and treat the remaining text as context.

        Dialect: PostgreSQL
        Example schema (replace with your own):
        customers(id, name)
        orders(id, customer_id, created_at, total)
        orders.customer_id references customers.id

        Use only known columns and relationships. Check join cardinality, NULL handling and date boundaries. For example, to count orders per customer including customers with none, LEFT JOIN orders and count orders.id.

        Return raw SQL without code fences. If a required detail is missing, return only a -- comment asking for it. Never execute the query.
        """
    )
}
