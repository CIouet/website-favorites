-- 网址收藏夹 · 共享后端
-- 在 Supabase Dashboard → SQL Editor 里整段执行一次即可。

create extension if not exists pgcrypto;

-- 共享文件夹：owner 把某个分类快照存在这里，成员只能按权限读取
create table if not exists public.folders (
  id uuid primary key default gen_random_uuid(),
  owner_id uuid not null references auth.users(id) on delete cascade,
  owner_email text not null default '',
  name text not null default '未命名分类',
  data jsonb not null default '{}'::jsonb,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now()
);

-- 成员：邀请时只填 email；对方登录后由 claim_folder_memberships 绑定 user_id
create table if not exists public.folder_members (
  id uuid primary key default gen_random_uuid(),
  folder_id uuid not null references public.folders(id) on delete cascade,
  email text not null,
  user_id uuid references auth.users(id) on delete cascade,
  role text not null default 'viewer' check (role in ('viewer', 'editor')),
  created_at timestamptz not null default now()
);

create unique index if not exists folder_members_folder_email_key
  on public.folder_members (folder_id, lower(email));
create index if not exists folder_members_user_idx
  on public.folder_members (user_id);

create or replace function public.touch_folders_updated_at()
returns trigger
language plpgsql
as $$
begin
  new.updated_at = now();
  return new;
end;
$$;

drop trigger if exists trg_folders_touch on public.folders;
create trigger trg_folders_touch
before update on public.folders
for each row execute function public.touch_folders_updated_at();

-- 用 security definer 辅助函数判断权限，避免 folders 与 members 的 RLS 互相递归
create or replace function public.folder_is_owner(fid uuid)
returns boolean
language sql
stable
security definer
set search_path = public
as $$
  select exists (
    select 1 from public.folders f
    where f.id = fid and f.owner_id = auth.uid()
  );
$$;

create or replace function public.folder_is_member(fid uuid)
returns boolean
language sql
stable
security definer
set search_path = public
as $$
  select exists (
    select 1 from public.folder_members m
    where m.folder_id = fid and m.user_id = auth.uid()
  );
$$;

-- 登录后把「发给这个邮箱的邀请」绑定到当前账号
create or replace function public.claim_folder_memberships()
returns integer
language plpgsql
security definer
set search_path = public
as $$
declare
  n integer;
begin
  if auth.uid() is null then
    return 0;
  end if;

  update public.folder_members m
     set user_id = auth.uid()
   where m.user_id is null
     and lower(m.email) = lower(coalesce(auth.jwt() ->> 'email', ''))
     and not exists (
       select 1 from public.folder_members x
       where x.folder_id = m.folder_id and x.user_id = auth.uid()
     );

  get diagnostics n = row_count;
  return n;
end;
$$;

revoke all on function public.folder_is_owner(uuid) from public;
revoke all on function public.folder_is_member(uuid) from public;
revoke all on function public.claim_folder_memberships() from public;
grant execute on function public.folder_is_owner(uuid) to authenticated;
grant execute on function public.folder_is_member(uuid) to authenticated;
grant execute on function public.claim_folder_memberships() to authenticated;

alter table public.folders enable row level security;
alter table public.folder_members enable row level security;

-- folders：owner 全权；成员只读；邀请未绑定前看不到
drop policy if exists folders_select on public.folders;
create policy folders_select on public.folders
for select to authenticated
using (
  owner_id = auth.uid()
  or public.folder_is_member(id)
);

drop policy if exists folders_insert on public.folders;
create policy folders_insert on public.folders
for insert to authenticated
with check (owner_id = auth.uid());

drop policy if exists folders_update on public.folders;
create policy folders_update on public.folders
for update to authenticated
using (owner_id = auth.uid())
with check (owner_id = auth.uid());

drop policy if exists folders_delete on public.folders;
create policy folders_delete on public.folders
for delete to authenticated
using (owner_id = auth.uid());

-- folder_members：owner 能看/邀请/移除；成员只能看自己的那条
drop policy if exists folder_members_select on public.folder_members;
create policy folder_members_select on public.folder_members
for select to authenticated
using (
  user_id = auth.uid()
  or public.folder_is_owner(folder_id)
);

drop policy if exists folder_members_insert on public.folder_members;
create policy folder_members_insert on public.folder_members
for insert to authenticated
with check (
  public.folder_is_owner(folder_id)
  and user_id is null
);

drop policy if exists folder_members_update on public.folder_members;
create policy folder_members_update on public.folder_members
for update to authenticated
using (public.folder_is_owner(folder_id))
with check (public.folder_is_owner(folder_id));

drop policy if exists folder_members_delete on public.folder_members;
create policy folder_members_delete on public.folder_members
for delete to authenticated
using (public.folder_is_owner(folder_id));

grant usage on schema public to authenticated;
grant select, insert, update, delete on public.folders to authenticated;
grant select, insert, update, delete on public.folder_members to authenticated;

-- 让 PostgREST 立即刷新 schema 缓存
notify pgrst, 'reload schema';
