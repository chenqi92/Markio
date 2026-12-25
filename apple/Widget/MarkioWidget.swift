import SwiftUI
import WidgetKit

struct MarkioWidgetEntry: TimelineEntry {
    let date: Date
    let recents: [(id: String, name: String)]
}

struct MarkioWidgetProvider: TimelineProvider {
    func placeholder(in context: Context) -> MarkioWidgetEntry {
        MarkioWidgetEntry(date: .now, recents: [])
    }

    func getSnapshot(in context: Context, completion: @escaping (MarkioWidgetEntry) -> Void) {
        completion(loadEntry())
    }

    func getTimeline(in context: Context, completion: @escaping (Timeline<MarkioWidgetEntry>) -> Void) {
        let entry = loadEntry()
        let next = Calendar.current.date(byAdding: .minute, value: 30, to: entry.date) ?? entry.date.addingTimeInterval(1800)
        completion(Timeline(entries: [entry], policy: .after(next)))
    }

    private func loadEntry() -> MarkioWidgetEntry {
        let shared = UserDefaults(suiteName: "group.com.welape.markio")
        let raw = (shared?.array(forKey: "widgetRecents") as? [[String: String]]) ?? []
        let items = raw.compactMap { dict -> (String, String)? in
            guard let id = dict["id"], let name = dict["name"], !id.isEmpty else { return nil }
            return (id, name)
        }
        return MarkioWidgetEntry(date: .now, recents: items)
    }
}

struct MarkioQuickWidgetView: View {
    let entry: MarkioWidgetEntry
    @Environment(\.widgetFamily) private var family

    private static let accent = Color(red: 0.18, green: 0.45, blue: 0.40)

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack(spacing: 8) {
                Link(destination: URL(string: "com.welape.markio://today")!) {
                    actionPill(title: "今天", symbol: "calendar")
                }
                Link(destination: URL(string: "com.welape.markio://quick-note")!) {
                    actionPill(title: "随手记", symbol: "square.and.pencil")
                }
            }

            if family != .systemSmall {
                VStack(alignment: .leading, spacing: 5) {
                    if entry.recents.isEmpty {
                        Text("最近没有打开的文档")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                    } else {
                        ForEach(entry.recents.prefix(family == .systemLarge ? 5 : 2), id: \.id) { item in
                            if let url = URL(string: "com.welape.markio://doc/\(item.id)") {
                                Link(destination: url) {
                                    HStack(spacing: 6) {
                                        Image(systemName: "doc.text")
                                            .font(.caption2)
                                            .foregroundStyle(Self.accent)
                                        Text(item.name)
                                            .font(.footnote.weight(.medium))
                                            .foregroundStyle(.primary)
                                            .lineLimit(1)
                                        Spacer(minLength: 0)
                                    }
                                }
                            }
                        }
                    }
                }
            }
            Spacer(minLength: 0)
        }
        .containerBackground(.fill.tertiary, for: .widget)
    }

    private func actionPill(title: String, symbol: String) -> some View {
        HStack(spacing: 4) {
            Image(systemName: symbol).font(.caption.weight(.semibold))
            Text(title).font(.caption.weight(.semibold))
        }
        .foregroundStyle(Self.accent)
        .padding(.horizontal, 10)
        .padding(.vertical, 6)
        .background(Self.accent.opacity(0.12), in: Capsule())
    }
}

@main
struct MarkioWidgets: WidgetBundle {
    var body: some Widget {
        MarkioEntryWidget()
    }
}

struct MarkioEntryWidget: Widget {
    let kind = "com.welape.markio.widget"

    var body: some WidgetConfiguration {
        StaticConfiguration(kind: kind, provider: MarkioWidgetProvider()) { entry in
            MarkioQuickWidgetView(entry: entry)
        }
        .configurationDisplayName("Markio")
        .supportedFamilies([.systemSmall, .systemMedium, .systemLarge])
    }
}
