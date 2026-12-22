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
    min_stock double precision not null default 0,
    min_stock_defined boolean not null default false,
    active boolean not null default true,
    legacy boolean not null default false,
    image_data_url text,
    source_row integer,
    source_current_stock double precision,
    source_opening_stock double precision,
    source_status text,
    extra jsonb not null default '{}'::jsonb,
    created_at timestamptz not null default now(),
    updated_at timestamptz not null default now()
);

create table if not exists public.stock_balances (
    item_id text not null references public.inventory_items(id) on delete restrict,
    warehouse text not null,
    quantity double precision not null default 0,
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
    quantity double precision,
    warehouse text not null default '',
    from_warehouse text,
    to_warehouse text,
    partner text not null default '',
    operator text not null default '',
    note text not null default '',
    source_alert text not null default '',
    source_before double precision,
    source_after double precision,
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
    status text not null check (status in ('preview','imported','verified','rejected')),
    counts jsonb not null default '{}'::jsonb,
    reconciliation jsonb not null default '{}'::jsonb,
    created_by uuid references auth.users(id),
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
end $$;

revoke all on public.warehouse_memberships from anon, authenticated;
grant select on public.warehouse_memberships to authenticated;
grant select, insert, update, delete on public.inventory_items, public.stock_balances,
  public.inventory_transactions, public.pending_movements, public.material_requests,
  public.warehouse_settings, public.warehouse_migration_runs to authenticated;

commit;
