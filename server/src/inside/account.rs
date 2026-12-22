//! 登录、成员、设备。

use axum::extract::{Path, State};
use axum::http::StatusCode;
use axum::response::Json;
use axum::routing::{delete, get, patch, post};
use axum::{Router, response::IntoResponse};
use markio_base::{Code, Error};
use serde::{Deserialize, Serialize};

use super::{From, Inside, Signed};
use crate::http::Reply;
use crate::members::{Member, Role, Session};

pub fn routes() -> Router<Inside> {
    Router::new()
        .route("/api/server", get(server))
        .route("/api/join", post(join))
        .route("/api/login", post(login))
        .route("/api/me", get(me))
        .route("/api/me/devices", get(devices))
        .route("/api/me/devices/{id}", delete(sign_out))
        .route("/api/members", get(members))
        .route("/api/members/{id}", patch(change_member).delete(disable_member))
        .route("/api/invites", post(invite))
}

/// 登录前客户端先问一句：这是不是 Markio，版本对不对得上。
#[derive(Serialize)]
struct About {
    app: &'static str,
    version: &'static str,
    api: u32,
    id: String,
}

async fn server(State(inside): State<Inside>) -> Json<About> {
    Json(About { app: "markio", version: env!("CARGO_PKG_VERSION"), api: 1, id: inside.id.to_string() })
}

#[derive(Deserialize)]
struct Join {
    code: String,
    name: String,
    password: String,
    #[serde(default)]
    device: String,
}

#[derive(Deserialize)]
struct Login {
    name: String,
    password: String,
    #[serde(default)]
    device: String,
}

#[derive(Serialize)]
struct Welcome {
    token: String,
    member: Member,
    server: String,
}

async fn join(State(inside): State<Inside>, From(ip): From, Json(form): Json<Join>) -> Reply<Json<Welcome>> {
    let (token, member) = inside.members.join(&form.code, &form.name, &form.password, &form.device, ip).await?;
    Ok(Json(Welcome { token, member, server: inside.id.to_string() }))
}

async fn login(State(inside): State<Inside>, From(ip): From, Json(form): Json<Login>) -> Reply<Json<Welcome>> {
    let (token, member) = inside.members.login(&form.name, &form.password, &form.device, ip).await?;
    Ok(Json(Welcome { token, member, server: inside.id.to_string() }))
}

async fn me(who: Signed) -> Json<Member> {
    Json(who.member)
}

#[derive(Serialize)]
struct Device {
    #[serde(flatten)]
    session: Session,
    /// 正在用的就是这一台。
    current: bool,
}

async fn devices(State(inside): State<Inside>, who: Signed) -> Reply<Json<Vec<Device>>> {
    let all = inside.members.sessions(who.member.id).await?;
    Ok(Json(all.into_iter().map(|session| Device { current: session.id == who.session, session }).collect()))
}

async fn sign_out(State(inside): State<Inside>, who: Signed, Path(id): Path<i64>) -> Reply<StatusCode> {
    inside.members.end_session(who.member.id, id).await?;
    Ok(StatusCode::NO_CONTENT)
}

async fn members(State(inside): State<Inside>, _: Signed) -> Reply<Json<Vec<Member>>> {
    Ok(Json(inside.members.all().await?))
}

#[derive(Deserialize)]
struct WithRole {
    role: Role,
}

async fn invite(State(inside): State<Inside>, who: Signed, Json(form): Json<WithRole>) -> Reply<impl IntoResponse> {
    admin(&who)?;
    let code = inside.members.invite(form.role).await?;
    Ok((StatusCode::CREATED, Json(serde_json::json!({ "code": code, "role": form.role }))))
}

async fn change_member(
    State(inside): State<Inside>,
    who: Signed,
    Path(id): Path<i64>,
    Json(form): Json<WithRole>,
) -> Reply<StatusCode> {
    admin(&who)?;
    inside.members.set_role(id, form.role).await?;
    Ok(StatusCode::NO_CONTENT)
}

async fn disable_member(State(inside): State<Inside>, who: Signed, Path(id): Path<i64>) -> Reply<StatusCode> {
    admin(&who)?;
    inside.members.disable(id).await?;
    Ok(StatusCode::NO_CONTENT)
}

pub(super) fn admin(who: &Signed) -> Reply<()> {
    if who.member.role == Role::Admin {
        return Ok(());
    }
    Err(Error::new(Code::Forbidden, "只有管理员可以"))?
}
