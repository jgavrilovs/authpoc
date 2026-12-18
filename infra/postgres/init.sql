create table portfolios (
    id   int primary key,
    name text not null
);

create table companies (
    id           int primary key,
    portfolio_id int not null references portfolios (id),
    name         text not null,
    sector       text not null,
    country      text not null
);

create table user_portfolios (
    user_id      text not null,
    portfolio_id int  not null references portfolios (id),
    primary key (user_id, portfolio_id)
);

-- The user's current portfolio and mode (Stage 3, Settings:Storage=Separate). version goes up by one on every change;
-- the Redis cache keeps only the highest version it has seen.
create table user_settings (
    user_id      text primary key,
    portfolio_id int  not null references portfolios (id),
    mode         text not null,
    version      int  not null
);

create table suggestions (
    id         int generated always as identity primary key,
    user_id    text not null,
    body       text not null,
    created_at timestamptz not null default now()
);

insert into portfolios (id, name) values (1, 'Retail'), (2, 'Automotive');

insert into companies (id, portfolio_id, name, sector, country) values
    (1,  1, 'IKEA',      'Home furnishing', 'Sweden'),
    (2,  1, 'H&M',       'Apparel',         'Sweden'),
    (3,  1, 'Zalando',   'E-commerce',      'Germany'),
    (4,  1, 'Carrefour', 'Grocery',         'France'),
    (5,  1, 'Tesco',     'Grocery',         'United Kingdom'),
    (6,  1, 'Lidl',      'Discount grocery','Germany'),
    (7,  2, 'Volvo',     'Trucks',          'Sweden'),
    (8,  2, 'Scania',    'Trucks',          'Sweden'),
    (9,  2, 'BMW',       'Passenger cars',  'Germany'),
    (10, 2, 'Renault',   'Passenger cars',  'France'),
    (11, 2, 'Toyota',    'Passenger cars',  'Japan'),
    (12, 2, 'Stellantis','Passenger cars',  'Netherlands');

-- Both users may see both portfolios.
insert into user_portfolios (user_id, portfolio_id) values
    ('staff:anna',    1), ('staff:anna',    2),
    ('customers:carl', 1), ('customers:carl', 2);
