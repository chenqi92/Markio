use super::*;
use crate::link::Card;

const LIBRARY: &str = "库";

fn wanted(path: &str, slug: &str, troubles: &[&str]) -> Wanted {
    Wanted {
        library: LIBRARY.into(),
        doc: DocId::generate(),
        path: path.parse().unwrap(),
        hash: ContentHash::of(b"1"),
        title: format!("{path} 的题目"),
        slug: slug.into(),
        locale: None,
        group: None,
        attachments: ContentHash::of(b""),
        uses: vec![],
        troubles: troubles.iter().map(|&why| why.to_owned()).collect(),
    }
}

/// 公开着的那一版。
fn shown(one: &Wanted, slug: &str) -> Public {
    let page = ContentHash::of(b"page");
    let card = Card {
        slug: slug.into(),
        locale: "zh-Hans".into(),
        title: "访客看到的".into(),
        group: None,
        updated_ms: 7,
        page,
    };
    let origin = Some((one.path.clone(), one.attachments));
    Public { library: one.library.clone(), doc: one.doc, card, source: one.hash, origin, by: Some("陈".into()) }
}

fn around(public: Vec<Public>) -> Around {
    Around { public, locale: "zh-Hans".into(), ..Around::default() }
}

fn list(wanted: &[&Wanted], around: &Around) -> Vec<Entry> {
    let ratings = Ratings::from([(("one".into(), "zh-Hans".into()), (3, 2))]);
    entries(wanted.iter().map(|&one| one.clone()).collect(), around, &ratings, &HashSet::from([LIBRARY.to_owned()]))
}

#[test]
fn 每一篇处在哪一步() {
    let one = wanted("一.md", "one", &["图片坏了"]);
    let entry =
        |around: &Around, one: &Wanted| list(&[one], around).into_iter().find(|entry| entry.doc == one.doc).unwrap();

    let public = around(vec![shown(&one, "one")]);
    let same = entry(&public, &one);
    assert_eq!((same.state, same.title.as_str(), same.reasons.len()), (Stage::Public, "访客看到的", 0));
    assert_eq!((same.updated_ms, same.by.as_deref(), same.solved, same.unsolved), (Some(7), Some("陈"), 3, 2));

    for changed in [
        Wanted { hash: ContentHash::of(b"2"), ..one.clone() },
        Wanted { attachments: ContentHash::of(b"2"), ..one.clone() },
    ] {
        let changed = entry(&public, &changed);
        assert_eq!((changed.state, changed.title.as_str()), (Stage::Changed, "访客看到的"));
        assert_eq!(changed.reasons, ["图片坏了"], "新的为什么公开不了");
    }

    let fine = wanted("二.md", "two", &[]);
    let waiting = entry(&public, &fine);
    assert_eq!((waiting.state, waiting.title.as_str(), waiting.updated_ms), (Stage::Waiting, "二.md 的题目", None));
    assert_eq!((waiting.solved, waiting.unsolved), (0, 0));
    assert_eq!(entry(&around(vec![]), &one).state, Stage::Blocked);
    let taken = entry(&public, &wanted("三.md", "one", &[]));
    assert_eq!((taken.state, taken.reasons.len(), taken.solved), (Stage::Blocked, 1, 0), "网址是别人的，次数也是");
}

#[test]
fn 看不到的库不列刚去掉属性的还列着() {
    let (b, a) = (wanted("b.md", "b-b", &[]), wanted("a.md", "a-a", &[]));
    let elsewhere = Wanted { library: "别人的库".into(), ..wanted("c.md", "c-c", &[]) };
    let still = wanted("d.md", "d-d", &[]);
    let mut direct = shown(&a, "e-e");
    (direct.doc, direct.origin) = (DocId::generate(), None);
    let around = around(vec![shown(&still, "d-d"), shown(&elsewhere, "c-c"), direct]);
    let all = list(&[&b, &a, &elsewhere], &around);
    let paths: Vec<&str> = all.iter().map(|entry| entry.path.as_str()).collect();
    assert_eq!(paths, ["a.md", "b.md", "d.md"], "按位置排好；不是从库里公开的不归这里管");
    assert_eq!(all[2].state, Stage::Public);
}
