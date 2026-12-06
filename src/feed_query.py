"""Read a consistent page of local inbox entries and its filtered count."""
from urllib.parse import parse_qs, urlsplit


PAGE_SIZE = 40
COLUMNS = ("id", "source", "method", "title", "body", "shown", "received", "link", "flagged", "done", "group_name")
FILTERS = {
    "open": "done = 0",
    "done": "done = 1",
    "flagged": "flagged = 1",
    "today": "date(received, 'localtime') = date('now', 'localtime')",
}


def get_feed(conn, url):
    query = urlsplit(url).query if isinstance(url, str) else url.query
    params = {key: values[-1] for key, values in parse_qs(query).items()}
    clauses = []
    values = []
    if params.get("source") in ("wechat", "chaoxing"):
        clauses.append("source = ?")
        values.append(params["source"])
    if params.get("group"):
        clauses.append("group_name = ?")
        values.append(params["group"])
    filter_clause = FILTERS.get(params.get("filter"))
    if filter_clause:
        clauses.append(filter_clause)
    search = params.get("q", "").strip()
    if search:
        # instr treats %, _ and backslashes as literal user input.
        clauses.append("instr(lower(title || ' ' || body || ' ' || coalesce(shown,'')), lower(?)) > 0")
        values.append(search)
    page_text = params.get("page", "1")
    page = int(page_text) if page_text.isascii() and page_text.isdigit() and len(page_text) <= 9 else 1
    offset = (max(1, page) - 1) * PAGE_SIZE
    where = " WHERE " + " AND ".join(clauses) if clauses else ""

    # SQLite starts a read snapshot on the first SELECT. Hold it across both
    # queries so that an arriving notification cannot shift the count or page.
    conn.execute("SAVEPOINT inbox_feed")
    try:
        total = conn.execute("SELECT count(*) FROM entries" + where, values).fetchone()[0]
        rows = conn.execute(
            "SELECT " + ", ".join(COLUMNS) + " FROM entries" + where
            + " ORDER BY received DESC, id DESC LIMIT ? OFFSET ?",
            [*values, PAGE_SIZE, offset],
        )
        return [dict(zip(COLUMNS, row)) for row in rows], total
    finally:
        conn.execute("RELEASE inbox_feed")
