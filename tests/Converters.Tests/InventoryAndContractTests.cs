using Diffra.Protocol;
using Diffra.RootFile;
using Diffra.Testing;

namespace Diffra.Converters.Tests;

/// <summary>Every inventory and contract format.</summary>
public static class InventoryAndContractTests
{
    private static Reading Packages(string converter, params string[] texts) => Reading.Of(DatasetCatalog.Inventory, converter, texts);

    private static string List(Reading read) => string.Join(' ', read.Keys("packages").Select(key => $"{key}@{read[$"packages/{key}#version"]}"));

    private static Reading Contract(string converter, string text, string path = "a.yml", params (string, string)[] options) => Reading.Of(
        DatasetCatalog.Contract,
        converter,
        new ConverterContext { Yaml = YamlJson.Convert, Options = options.ToDictionary(option => option.Item1, option => option.Item2) },
        (path, text));

    private static void Has(Reading read, string element, string shape, string impacts) =>
        Check.Equal($"{shape} | {impacts}", $"{read[$"elements/{element}#shape"]} | {read[$"elements/{element}#onAdd"]} {read[$"elements/{element}#onChange"]} {read[$"elements/{element}#onRemove"]}", element);

    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("Inventory")
            .Test("cyclonedx, JSON and XML", CycloneDx)
            .Test("spdx leaves out the package it describes", Spdx)
            .Test("npm-lock keeps every version of a package together", NpmLock)
            .Test("pnpm-lock and yarn-lock", OtherNodeLocks)
            .Test("cargo-lock, poetry-lock and uv-lock leave out local packages", TomlLocks)
            .Test("nuget-lock reads both files", NuGet)
            .Test("go-mod, pip-requirements, composer-lock and gemfile-lock", OtherLocks)
            .Test("licences reads rig's inventory", Licences);
        suite.Group("Contracts")
            .Test("openapi tells a request from a response", OpenApi)
            .Test("json-schema follows references and stops at a circle", JsonSchema)
            .Test("graphql", GraphQL)
            .Test("protobuf names a field by its number", Protobuf)
            .Test("public-api reads Roslyn and Kotlin listings", PublicApi)
            .Test("terraform-plan records names, never values", Terraform)
            .Test("kubernetes records names, never values", Kubernetes)
            .Test("sql-schema", SqlSchema)
            .Test("github-workflows", GitHubWorkflows)
            .Test("codeowners and dotenv", CodeOwnersAndDotEnv)
            .Test("yaml keeps types, merges and limits aliases", Yaml);
    }

    private static void CycloneDx()
    {
        var json = Packages("cyclonedx", """{"bomFormat":"CycloneDX","components":[{"type":"library","name":"x","version":"1","purl":"pkg:npm/%40s/x@1.0.0?a=b","licenses":[{"license":{"id":"MIT"}}]},{"type":"library","group":"g","name":"y","version":"2","scope":"excluded","components":[{"type":"file","name":"z"}]}]}""");
        Check.Equal("file/z@ library/g/y@2 npm/@s/x@1.0.0", List(json));
        Check.Equal("MIT", json["packages/npm/@s/x#licence"]);
        Check.Equal("development", json["packages/library/g/y#scope"]);
        Check.Equal("1", json["licences/MIT"]);
        Check.Equal("2", json["licences/unknown"]);
        var xml = Packages("cyclonedx", """<bom xmlns="http://cyclonedx.org/schema/bom/1.5"><metadata><component type="application"><name>me</name></component></metadata><components><component type="library"><name>Serilog</name><version>4.0.0</version><licenses><license><id>Apache-2.0</id></license></licenses><purl>pkg:nuget/Serilog@4.0.0</purl></component></components></bom>""");
        Check.Equal("nuget/Serilog@4.0.0", List(xml));
        Check.Equal("Apache-2.0", xml["packages/nuget/Serilog#licence"]);
        Check.Contains("not a CycloneDX", Packages("cyclonedx", "{}").Problem);
    }

    private static void Spdx()
    {
        const string text = """{"spdxVersion":"SPDX-2.3","documentDescribes":["SPDXRef-me"],"packages":[{"SPDXID":"SPDXRef-me","name":"me"},{"SPDXID":"a","name":"left-pad","versionInfo":"1.0","licenseConcluded":"NOASSERTION","licenseDeclared":"WTFPL","externalRefs":[{"referenceType":"purl","referenceLocator":"pkg:npm/left-pad@1.0"}]}]}""";
        Check.Equal("npm/left-pad@1.0", List(Packages("spdx", text)));
        Check.Equal("WTFPL", Packages("spdx", $$"""{"sbom":{{text}}}""")["packages/npm/left-pad#licence"]);
    }

    private static void NpmLock()
    {
        var read = Packages("npm-lock", """{"lockfileVersion":3,"packages":{"":{"name":"me"},"node_modules/a":{"version":"1.0.0","license":"MIT","dev":true},"node_modules/b/node_modules/a":{"version":"2.0.0","license":"MIT"},"node_modules/@s/c":{"version":"3.0.0"},"node_modules/w":{"resolved":"w","link":true}}}""");
        Check.Equal("npm/@s/c@3.0.0 npm/a@1.0.0, 2.0.0", List(read));
        Check.Equal("runtime", read["packages/npm/a#scope"], "one use that ships is enough");
        Check.Equal("3", read.Result.Sources[0].FormatVersion);
        Check.Contains("version 2 or 3", Packages("npm-lock", """{"lockfileVersion":1}""").Problem);
    }

    private static void OtherNodeLocks()
    {
        Check.Equal("npm/@s/b@2.0.0 npm/a@1.0.0", List(Packages("pnpm-lock", "lockfileVersion: '9.0'\nimporters:\n  .:\n    a@9: x\npackages:\n\n  a@1.0.0:\n    resolution: {}\n\n  '@s/b@2.0.0(a@1.0.0)':\n    resolution: {}\n\nsnapshots:\n  c@1:\n")));
        Check.Equal("npm/@s/b@2.0.0 npm/a@1.0.0", List(Packages("pnpm-lock", "lockfileVersion: '6.0'\npackages:\n  /a@1.0.0:\n    x: y\n  /@s/b@2.0.0(a@1.0.0):\n    x: y\n")));
        Check.Equal("npm/@s/b@2.0.0 npm/a@1.0.1", List(Packages("yarn-lock", "# yarn lockfile v1\n\na@^1.0.0, a@~1.0.1:\n  version \"1.0.1\"\n  dependencies:\n    x \"1\"\n\n\"@s/b@^2\":\n  version \"2.0.0\"\n")));
        Check.Equal("npm/a@1.0.1", List(Packages("yarn-lock", "__metadata:\n  version: 8\n\n\"a@npm:^1.0.0\":\n  version: 1.0.1\n\n\"me@workspace:.\":\n  version: 0.0.0\n")));
        Check.Contains("not a pnpm-lock.yaml", Packages("pnpm-lock", "a: b").Problem);
    }

    private static void TomlLocks()
    {
        Check.Equal("cargo/serde@1.0.0", List(Packages("cargo-lock", "version = 4\n\n[[package]]\nname = \"me\"\nversion = \"0.1.0\"\ndependencies = [\n \"serde\",\n]\n\n[[package]]\nname = \"serde\"\nversion = \"1.0.0\"\nsource = \"registry+x\"\n")));
        Check.Equal("pypi/attrs@23.1", List(Packages("uv-lock", "version = 1\n[[package]]\nname = \"me\"\nversion = \"0\"\nsource = { virtual = \".\" }\n[[package]]\nname = \"attrs\"\nversion = \"23.1\"\nsource = { registry = \"x\" }\n")));
        Check.Equal("development", Packages("poetry-lock", "[[package]]\nname = \"pytest\"\nversion = \"8\"\ncategory = \"dev\"\n[package.dependencies]\nname = \"no\"\n")["packages/pypi/pytest#scope"]);
    }

    private static void NuGet()
    {
        Check.Equal("nuget/A@1.0.0 nuget/B@2.0.0", List(Packages("nuget-lock", """{"version":1,"dependencies":{"net10.0":{"A":{"type":"Direct","resolved":"1.0.0"},"B":{"type":"Transitive","resolved":"2.0.0"},"me":{"type":"Project"}}}}""")));
        Check.Equal("nuget/A@1.0.0", List(Packages("nuget-lock", """{"libraries":{"A/1.0.0":{"type":"package"},"Me/1.0.0":{"type":"project"}}}""")));
    }

    private static void OtherLocks()
    {
        Check.Equal("golang/x.org/a@v1.0.0 golang/x.org/b@v2.0.0", List(Packages("go-mod", "module m\n\ngo 1.24\n\nrequire x.org/a v1.0.0\nrequire (\n\tx.org/b v2.0.0 // indirect\n)\nreplace x.org/a => ../a\n")));
        Check.Equal("pypi/flask@3.0 pypi/typing-extensions@4", List(Packages("pip-requirements", "# c\nFlask[async]==3.0 ; python_version > '3'\ntyping_extensions===4 \\\n    --hash=sha256:x\n-r other.txt\n")));
        Check.Equal("composer/a/b@v1 composer/c/d@v2", List(Packages("composer-lock", """{"packages":[{"name":"a/b","version":"v1","license":["MIT"]}],"packages-dev":[{"name":"c/d","version":"v2"}]}""")));
        Check.Equal("gem/rack@3.0", List(Packages("gemfile-lock", "GEM\n  remote: x\n  specs:\n    rack (3.0)\n      a (>= 1)\n\nPLATFORMS\n    ruby (1)\n")));
    }

    private static void Licences()
    {
        var read = Packages("licences", """{"schema":"x","schema_version":1,"repos":[{"repo":"o/r","contexts":{"shipped":{"packages":3,"licenses":[{"license":"MIT","tier":1,"packages":3}]},"tooling":{"licenses":[{"license":"MPL-2.0","packages":1}]}},"exceptions":[{"ecosystem":"npm","package":"lightningcss","license":"MPL-2.0","context":"tooling"}]}],"stale_exceptions":[{"package":"old"}]}""");
        Check.Equal("3", read["licences/shipped: MIT"]);
        Check.Equal("MPL-2.0", read["packages/exception/npm/lightningcss#licence"]);
        Check.Equal("4", read["total"]);
        Check.Contains("old matched nothing", read.Result.Notes.Single());
    }

    private static void OpenApi()
    {
        var read = Contract("openapi", """
            openapi: 3.0.0
            paths:
              /pets/{id}:
                parameters:
                  - { name: id, in: path, required: true, schema: { type: string } }
                post:
                  requestBody:
                    required: true
                    content:
                      application/json: { schema: { $ref: '#/components/schemas/Pet' } }
                  responses:
                    '200':
                      content:
                        application/json: { schema: { $ref: '#/components/schemas/Pet' } }
            components:
              schemas:
                Pet:
                  type: object
                  required: [name]
                  properties:
                    name: { type: string, maxLength: 10 }
                    kind: { type: string, enum: [cat, dog] }
                    friends: { type: array, items: { $ref: '#/components/schemas/Pet' } }
            """);
        Has(read, "POST /pets/{id}", "active", "compatible review breaking");
        Has(read, "POST /pets/{id} path id", "string required", "breaking breaking review");
        Has(read, "POST /pets/{id} body.name", "string maxLength=10 required", "breaking breaking review");
        Has(read, "POST /pets/{id} body.kind = cat", "allowed", "compatible breaking breaking");
        Has(read, "POST /pets/{id} 200 body.name", "string maxLength=10 required", "compatible breaking breaking");
        Has(read, "POST /pets/{id} 200 body.kind = cat", "allowed", "review breaking compatible");
        Has(read, "POST /pets/{id} 200 body.friends[]", "Pet (recursive)", "compatible breaking breaking");
        Check.Contains("not an OpenAPI", Contract("openapi", "a: b").Problem);
    }

    private static void JsonSchema()
    {
        const string text = """{"type":"object","required":["a"],"properties":{"a":{"$ref":"#/$defs/n"},"b":{"oneOf":[{"type":"string"},{"$ref":"#/$defs/n"}]}},"$defs":{"n":{"type":"object","properties":{"next":{"$ref":"#/$defs/n"}}}}}""";
        var read = Contract("json-schema", text);
        Has(read, "a", "object required", "breaking breaking breaking");
        Has(read, "a.next", "n (recursive)", "compatible breaking breaking");
        Has(read, "b<n>", "object optional", "compatible breaking breaking");
        Has(Contract("json-schema", text, "a", ("direction", "output")), "a", "object required", "compatible breaking breaking");
    }

    private static void GraphQL()
    {
        var read = Contract("graphql", """
            "The root" schema { query: Query }
            type Query implements Node & Other @key(fields: "id") { # comment
              '''
              users(first: Int = 10, after: String!): [User!]! @deprecated(reason: "x")
            }
            enum Role { ADMIN USER }
            union Hit = | User | Role
            input New { name: String!, age: Int = 3 }
            directive @key(fields: String!) repeatable on OBJECT | INTERFACE
            scalar Date
            extend type Query { me: User }
            """.Replace("'''", "\"\"\"The users. {not a block}\"\"\"", StringComparison.Ordinal));
        Has(read, "Query.users", "[User!]!", "compatible breaking breaking");
        Has(read, "Query.users(after)", "String!", "breaking breaking breaking");
        Has(read, "Query.users(first)", "Int = 10", "compatible breaking breaking");
        Has(read, "Role.ADMIN", "allowed", "review breaking breaking");
        Has(read, "New.name", "String!", "breaking breaking breaking");
        Has(read, "Query.me", "User", "compatible breaking breaking");
        Has(read, "Hit | User", "allowed", "review breaking breaking");
        Check.True(read["elements/Query implements Other#shape"] is not null && read["elements/Date#shape"] == "scalar", "interfaces and scalars");
        Check.Contains("where a definition belongs", Contract("graphql", "hello").Problem);
        Check.Contains("ends inside", Contract("graphql", "type A { b: [").Problem);
    }

    private static void Protobuf()
    {
        var read = Contract("protobuf", """
            syntax = "proto3"; // {
            package a.b;
            option go_package = "x";
            message User {
              reserved 4, 5 to 7;
              string name = 1 [deprecated = true];
              map<string, int32> tags = 2;
              oneof contact { string email = 8; }
              enum Kind { NONE = 0; }
              message Inner { repeated bytes data = 1; }
            }
            service Users { rpc Get (GetRequest) returns (stream User) { option (x) = { get: "/y" }; } }
            """);
        Has(read, "a.b.User.1", "string name", "compatible breaking breaking");
        Has(read, "a.b.User.2", "map<string, int32> tags", "compatible breaking breaking");
        Has(read, "a.b.User.8", "oneof contact string email", "compatible breaking breaking");
        Has(read, "a.b.User.Kind.0", "NONE", "review breaking breaking");
        Has(read, "a.b.User.Inner.1", "repeated bytes data", "compatible breaking breaking");
        Has(read, "a.b.Users/Get", "( GetRequest ) returns ( stream User )", "compatible breaking breaking");
    }

    private static void PublicApi()
    {
        var roslyn = Contract("public-api", "#nullable enable\nN.C\nN.C.Old() -> void\n*REMOVED*N.C.Old() -> void\n");
        Check.Equal("N.C", string.Join('|', roslyn.Keys("elements")));
        var kotlin = Contract("public-api", "public final class a/B {\n\tpublic fun x ()V\n}\n");
        Check.Equal("public final class a/B|public final class a/B :: public fun x ()V", string.Join('|', kotlin.Keys("elements")));
    }

    private static void Terraform()
    {
        var read = Contract("terraform-plan", """{"format_version":"1.2","planned_values":{},"resource_changes":[{"address":"db.main","change":{"actions":["delete","create"]}},{"address":"fn.a","change":{"actions":["update"],"before":{"env":"old-secret","x":1},"after":{"env":"new-secret","x":1}}},{"address":"same","change":{"actions":["no-op"]}}]}""");
        Has(read, "db.main", "delete+create", "breaking breaking compatible");
        Has(read, "fn.a", "update: env", "review review compatible");
        Check.Equal("2", read["total"]);
        Check.Absent("secret", read.Result.Data!);
    }

    private static void Kubernetes()
    {
        var read = Contract("kubernetes", """
            apiVersion: apps/v1
            kind: Deployment
            metadata: { name: web, namespace: prod }
            spec:
              replicas: 3
              template:
                spec:
                  containers:
                    - name: app
                      image: app:1
                      env: [{ name: TOKEN, value: hunter2 }]
                      resources: { limits: { cpu: 500m } }
                      securityContext: { privileged: true }
            ---
            apiVersion: rbac.authorization.k8s.io/v1
            kind: ClusterRole
            metadata: { name: r }
            rules: [{ resources: [secrets], verbs: [get] }]
            ---
            """);
        Has(read, "Deployment prod/web app image", "app:1", "review review review");
        Has(read, "Deployment prod/web replicas", "3", "review review review");
        Has(read, "Deployment prod/web app limits.cpu", "500m", "review review review");
        Has(read, "Deployment prod/web app privileged", "true", "review review review");
        Has(read, "ClusterRole r may get secrets", "granted", "review review compatible");
        Check.Absent("hunter2", read.Result.Data!);
    }

    private static void SqlSchema()
    {
        var read = Contract("sql-schema", """
            -- a dump
            CREATE TABLE public.users (
                id bigint NOT NULL,
                "name" character varying(255) DEFAULT 'a;b'::character varying NOT NULL,
                price numeric(10,2),
                CONSTRAINT users_pk PRIMARY KEY (id)
            );
            CREATE UNIQUE INDEX IF NOT EXISTS by_name ON public.users USING btree (name);
            CREATE FUNCTION f(a int) RETURNS int AS $$ begin; return 1; end; $$ LANGUAGE plpgsql;
            CREATE VIEW v AS SELECT 1;
            ALTER TABLE x ADD y int;
            """);
        Has(read, "public.users.id", "bigint not null", "breaking breaking breaking");
        Check.Equal("compatible", read["elements/public.users.name#onAdd"], "a default fills it");
        Has(read, "public.users.price", "numeric(10,2)", "compatible breaking breaking");
        Check.Equal("constraint", read["elements/public.users constraint users_pk primary key ( id )#kind"]);
        Check.Contains("unique", read["elements/index by_name#shape"]!);
        Has(read, "function f", "( a int ) RETURNS int", "compatible review breaking");
        Has(read, "view v", "declared", "compatible review breaking");
        Check.Equal("8", read["total"]);
    }

    private static void GitHubWorkflows()
    {
        var read = Contract("github-workflows", """
            on: [push, pull_request_target]
            permissions: { contents: write }
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - uses: actions/checkout@v7
                  - uses: ./local
                  - uses: a/b@3d3c42e5aac5ba805825da76410c181273ba90b1
            """, ".github/workflows/ci.yml");
        Has(read, "ci.yml on pull_request_target", "declared", "breaking review review");
        Has(read, "ci.yml permission contents", "write", "review review compatible");
        Has(read, "ci.yml uses actions/checkout", "v7", "review review compatible");
        Check.Equal("compatible", read["elements/ci.yml uses a/b#onAdd"], "a pinned action");
        Has(read, "ci.yml build", "ubuntu-latest", "compatible review review");
    }

    private static void CodeOwnersAndDotEnv()
    {
        var owners = Contract("codeowners", "# c\n* @b @a\n/docs/ # nobody\n");
        Has(owners, "*", "@a @b", "review review review");
        Has(owners, "/docs/", "no owner", "review review review");
        var variables = Contract("dotenv", "export A=secret\nB=\n#C=1\n");
        Has(variables, "A", "has a default", "compatible review review");
        Has(variables, "B", "has no default", "breaking review review");
        Check.Absent("secret", variables.Result.Data!);
    }

    private static void Yaml()
    {
        string Json(string yaml) => YamlJson.Convert(System.Text.Encoding.UTF8.GetBytes(yaml)).RootElement.GetRawText();
        Check.Equal("""[{"a":1,"b":"1","c":1.5,"d":true,"e":null,"f":"on","g":"01"}]""", Json("a: 1\nb: '1'\nc: 1.5\nd: true\ne:\nf: on\ng: 01\n"));
        Check.Equal("""[{"x":{"p":1},"y":{"p":2},"z":{"q":3,"p":1}}]""", Json("x: &x { p: 1 }\ny: { <<: *x, p: 2 }\nz: { <<: *x, q: 3 }\n"));
        Check.Equal("[1,2]", Json("1\n---\n2\n"));
        var bomb = "a0: &a0 [x,x,x,x,x,x,x,x,x,x]\n" + string.Concat(Enumerable.Range(1, 9).Select(level => $"a{level}: &a{level} [{string.Join(',', Enumerable.Repeat($"*a{level - 1}", 10))}]\n"));
        Check.Contains("1,000,000", Check.Throws<InvalidDataException>(() => Json(bomb)).Message);
        Check.Contains("not valid YAML", Check.Throws<InvalidDataException>(() => Json("a: [")).Message);
        Check.Contains("has no anchor", Check.Throws<InvalidDataException>(() => Json("a: *b")).Message);
    }
}
