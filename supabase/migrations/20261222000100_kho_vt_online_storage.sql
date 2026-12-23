-- Kho-VT online storage foundation.
-- Apply only to the explicitly authorized Kho-VT Supabase project after project ownership is verified.
-- No workbook data is imported by this migration. All business tables start empty.
begin;

create table if not exists public.warehouse_memberships (
    user_id uuid primary key references auth.users(id) on delete cascade,
    role text not null check (role in ('owner','manager','operator','viewer')),
    active boolean not null default true,
    created_at timestamptz not null default now(),
    updated_at timestamptz not null default now()
);

create table if not exists public.inventory_items (
    id text primary key,
    sku text not null unique,
    barcode text not null default '',
    name text not null,
    category text not null default 'Vật tư khác',
    unit text not null default 'Cái',
    department text not null default '',
    min_stock numeric not null default 0,
    min_stock_defined boolean not null default false,
    active boolean not null default true,
    legacy boolean not null default false,
    image_data_url text,
    source_row integer,
    source_current_stock numeric,
    source_opening_stock numeric,
    source_status text,
    extra jsonb not null default '{}'::jsonb,
    created_at timestamptz not null default now(),
    updated_at timestamptz not null default now()
);

create table if not exists public.stock_balances (
    item_id text not null references public.inventory_items(id) on delete restrict,
    warehouse text not null,
    quantity numeric not null default 0,
    updated_at timestamptz not null default now(),
    primary key (item_id, warehouse)
);

create table if not exists public.inventory_transactions (
    id text primary key,
    doc_no text not null default '',
    reference_no text not null default '',
    transaction_date date,
    transaction_type text not null default '',
    sku text not null,
    item_name text not null default '',
    category text not null default '',
    unit text not null default '',
    quantity numeric,
    warehouse text not null default '',
    from_warehouse text,
    to_warehouse text,
    partner text not null default '',
    operator text not null default '',
    note text not null default '',
    source_alert text not null default '',
    source_before numeric,
    source_after numeric,
    source_row integer,
    legacy boolean not null default false,
    affects_stock boolean not null default false,
    quality_flag text,
    extra jsonb not null default '{}'::jsonb,
    created_at timestamptz not null default now()
);
create index if not exists inventory_transactions_sku_date_idx
    on public.inventory_transactions (sku, transaction_date desc);
create index if not exists inventory_transactions_doc_no_idx
    on public.inventory_transactions (doc_no);

create table if not exists public.pending_movements (
    id text primary key,
    doc_no text not null default '',
    reference_no text not null default '',
    movement_date date not null,
    movement_type text not null,
    warehouse text not null default '',
    to_warehouse text not null default '',
    partner text not null default '',
    operator text not null default '',
    note text not null default '',
    status text not null default 'Chờ xác nhận',
    created_at timestamptz not null default now(),
    lines jsonb not null default '[]'::jsonb,
    extra jsonb not null default '{}'::jsonb
);

create table if not exists public.material_requests (
    id text primary key,
    doc_no text not null default '',
    request_type text not null default 'Yêu cầu cấp vật tư',
    request_date date not null,
    needed_by date,
    department text not null default '',
    warehouse text not null default '',
    requester text not null default '',
    recipient text not null default '',
    note text not null default '',
    status text not null default 'Chờ xử lý',
    lines jsonb not null default '[]'::jsonb,
    extra jsonb not null default '{}'::jsonb
);

create table if not exists public.warehouse_settings (
    setting_key text primary key,
    setting_value jsonb not null,
    updated_at timestamptz not null default now()
);

create table if not exists public.warehouse_migration_runs (
    id uuid primary key default gen_random_uuid(),
    source_fingerprint text not null,
    source_file_name text not null,
    source_byte_length bigint not null check (source_byte_length >= 0),
    status text not null check (status in ('preview','importing','imported','verified','rejected')),
    counts jsonb not null default '{}'::jsonb,
    reconciliation jsonb not null default '{}'::jsonb,
    created_by uuid references auth.users(id) default auth.uid(),
    created_at timestamptz not null default now(),
    verified_at timestamptz
);

alter table public.warehouse_memberships enable row level security;
alter table public.inventory_items enable row level security;
alter table public.stock_balances enable row level security;
alter table public.inventory_transactions enable row level security;
alter table public.pending_movements enable row level security;
alter table public.material_requests enable row level security;
alter table public.warehouse_settings enable row level security;
alter table public.warehouse_migration_runs enable row level security;

drop policy if exists warehouse_memberships_read_self on public.warehouse_memberships;
create policy warehouse_memberships_read_self on public.warehouse_memberships
for select to authenticated using (user_id = (select auth.uid()));

do $$
declare t text;
begin
  foreach t in array array['inventory_items','stock_balances','inventory_transactions','pending_movements','material_requests','warehouse_settings','warehouse_migration_runs']
  loop
    execute format('drop policy if exists %I on public.%I', t || '_member_read', t);
    execute format(
      'create policy %I on public.%I for select to authenticated using (exists (select 1 from public.warehouse_memberships m where m.user_id = (select auth.uid()) and m.active))',
      t || '_member_read', t);
    execute format('drop policy if exists %I on public.%I', t || '_member_write', t);
    execute format(
      'create policy %I on public.%I for all to authenticated using (exists (select 1 from public.warehouse_memberships m where m.user_id = (select auth.uid()) and m.active and m.role in (''owner'',''manager'',''operator''))) with check (exists (select 1 from public.warehouse_memberships m where m.user_id = (select auth.uid()) and m.active and m.role in (''owner'',''manager'',''operator'')))',
      t || '_member_write', t);
  end loop;
end $;

-- Operators must not write stock balances or ledger rows through direct
-- PostgREST table mutations. Their only live stock-write path is the audited
-- atomic RPC below. Owner/manager retain controlled migration/admin access.
drop policy if exists stock_balances_member_write on public.stock_balances;
create policy stock_balances_admin_write on public.stock_balances
for all to authenticated
using (exists (select 1 from public.warehouse_memberships m
    where m.user_id = (select auth.uid()) and m.active and m.role in ('owner','manager')))
with check (exists (select 1 from public.warehouse_memberships m
    where m.user_id = (select auth.uid()) and m.active and m.role in ('owner','manager')));

drop policy if exists inventory_transactions_member_write on public.inventory_transactions;
create policy inventory_transactions_admin_write on public.inventory_transactions
for all to authenticated
using (exists (select 1 from public.warehouse_memberships m
    where m.user_id = (select auth.uid()) and m.active and m.role in ('owner','manager')))
with check (exists (select 1 from public.warehouse_memberships m
    where m.user_id = (select auth.uid()) and m.active and m.role in ('owner','manager')));

revoke all on public.warehouse_memberships from anon, authenticated;
grant select on public.warehouse_memberships to authenticated;
grant select, insert, update, delete on public.inventory_items, public.stock_balances,
  public.inventory_transactions, public.pending_movements, public.material_requests,
  public.warehouse_settings, public.warehouse_migration_runs to authenticated;


-- Runtime posting is atomic and idempotent. Historical imports intentionally
-- continue to use upsert; live stock changes must use this RPC.
create or replace function public.apply_inventory_movement(
    p_transaction jsonb,
    p_balance_deltas jsonb
) returns jsonb
language plpgsql
security definer
set search_path = pg_catalog, public, pg_temp
as $
declare
    v_id text;
    v_delta jsonb;
    v_item_id text;
    v_warehouse text;
    v_quantity numeric;
    v_role text;
begin
    if auth.uid() is null then
        raise exception 'authentication_required' using errcode = '42501';
    end if;

    select role into v_role
    from public.warehouse_memberships
    where user_id = auth.uid() and active = true;

    if coalesce(v_role, '') not in ('owner', 'manager', 'operator') then
        raise exception 'warehouse_write_permission_required' using errcode = '42501';
    end if;

    v_id := nullif(p_transaction->>'id', '');
    if v_id is null then
        raise exception 'transaction_id_required' using errcode = '22023';
    end if;
    if jsonb_typeof(p_balance_deltas) <> 'array' then
        raise exception 'balance_deltas_must_be_array' using errcode = '22023';
    end if;
    if jsonb_array_length(p_balance_deltas) = 0 then
        raise exception 'at_least_one_balance_delta_required' using errcode = '22023';
    end if;
    if coalesce((p_transaction->>'affects_stock')::boolean, true) is false then
        raise exception 'non_stock_transaction_cannot_use_inventory_posting' using errcode = '22023';
    end if;

    -- The transaction primary key is the idempotency key. A retry after a
    -- network timeout returns duplicate=true and never applies stock twice.
    insert into public.inventory_transactions (
        id, doc_no, reference_no, transaction_date, transaction_type,
        sku, item_name, category, unit, quantity, warehouse,
        from_warehouse, to_warehouse, partner, operator, note,
        source_alert, source_before, source_after, source_row,
        legacy, affects_stock, quality_flag, extra
    ) values (
        v_id, coalesce(p_transaction->>'doc_no',''),
        coalesce(p_transaction->>'reference_no',''),
        nullif(p_transaction->>'transaction_date','')::date,
        coalesce(p_transaction->>'transaction_type',''),
        coalesce(p_transaction->>'sku',''),
        coalesce(p_transaction->>'item_name',''),
        coalesce(p_transaction->>'category',''),
        coalesce(p_transaction->>'unit',''),
        nullif(p_transaction->>'quantity','')::numeric,
        coalesce(p_transaction->>'warehouse',''),
        p_transaction->>'from_warehouse', p_transaction->>'to_warehouse',
        coalesce(p_transaction->>'partner',''), coalesce(p_transaction->>'operator',''),
        coalesce(p_transaction->>'note',''), coalesce(p_transaction->>'source_alert',''),
        nullif(p_transaction->>'source_before','')::numeric,
        nullif(p_transaction->>'source_after','')::numeric,
        nullif(p_transaction->>'source_row','')::integer,
        coalesce((p_transaction->>'legacy')::boolean,false),
        coalesce((p_transaction->>'affects_stock')::boolean,true),
        p_transaction->>'quality_flag',
        coalesce(p_transaction->'extra','{}'::jsonb)
    ) on conflict (id) do nothing;

    if not found then
        return jsonb_build_object('ok', true, 'duplicate', true, 'transaction_id', v_id);
    end if;

    for v_delta in select value from jsonb_array_elements(p_balance_deltas)
    loop
        v_item_id := nullif(v_delta->>'item_id','');
        v_warehouse := nullif(v_delta->>'warehouse','');
        begin
            v_quantity := (v_delta->>'delta')::numeric;
        exception when others then
            raise exception 'invalid_balance_delta' using errcode = '22023';
        end;
        if v_item_id is null or v_warehouse is null or v_quantity is null
           or v_quantity = 'NaN'::numeric or abs(v_quantity) = 'Infinity'::numeric then
            raise exception 'invalid_balance_delta' using errcode = '22023';
        end if;
        if not exists (select 1 from public.inventory_items i where i.id = v_item_id) then
            raise exception 'inventory_item_not_found: %', v_item_id using errcode = '23503';
        end if;

        insert into public.stock_balances(item_id, warehouse, quantity, updated_at)
        values (v_item_id, v_warehouse, v_quantity, now())
        on conflict (item_id, warehouse) do update
          set quantity = public.stock_balances.quantity + excluded.quantity,
              updated_at = now();
    end loop;

    return jsonb_build_object('ok', true, 'duplicate', false, 'transaction_id', v_id);
end;
$;

revoke all on function public.apply_inventory_movement(jsonb, jsonb) from public, anon;
grant execute on function public.apply_inventory_movement(jsonb, jsonb) to authenticated;

-- Do not expose membership administration to ordinary clients. The first
-- owner must be provisioned by a trusted project owner in the Supabase SQL
-- editor after verifying the target project and Auth user UUID.

commit;
