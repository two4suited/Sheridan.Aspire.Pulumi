// Writes azure-native.json: the part of the azure-native schema that the packages use, which SchemaCheck.cs reads.
// Run it after using a new "azure-native:..." token in src/ (or InfrastructureResourceTests.cs), or after moving to another provider version:
//
//   pulumi package get-schema azure-native > /tmp/azure-native-schema.json   (about 500 MB, takes a few minutes)
//   node tests/Sheridan.Aspire.Pulumi.Tests/Schema/update-schema.mjs /tmp/azure-native-schema.json
import { readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const src = join(here, '../../../src');
const schema = JSON.parse(readFileSync(process.argv[2], 'utf8'));

// The tokens a user writes with AddPulumiInfrastructure are in no package: these are the ones its tests (and docs sample) use.
const files = readdirSync(src, { recursive: true })
  .filter((file) => file.endsWith('.cs') && !/(^|\/)(bin|obj)\//.test(file))
  .map((file) => join(src, file))
  .concat(join(here, '../InfrastructureResourceTests.cs'));

const tokens = new Set();
for (const file of files) {
  for (const [, token] of readFileSync(file, 'utf8').matchAll(/"(azure-native:[a-z0-9]+(?:\/[a-z0-9]+)?:[A-Za-z0-9]+)"/g)) tokens.add(token);
}

const types = {};
const sorted = (o) => Object.fromEntries(Object.entries(o).sort(([a], [b]) => (a < b ? -1 : 1)));

// "string", "[]<type>", "{}<type>", "#<name of an object, enum or union type>", or "any".
function typeOf(t) {
  if (t.oneOf) {
    if (t.discriminator?.mapping) {
      // One of several object types, chosen by the value of a property.
      const mapping = Object.fromEntries(Object.entries(t.discriminator.mapping).map(([value, $ref]) => [value, typeOf({ $ref })]));
      const name = [...new Set(Object.values(mapping))].map((r) => r.slice(1)).join('|');
      types[name] = { discriminator: t.discriminator.propertyName, mapping };
      return `#${name}`;
    }
    const refs = t.oneOf.map(typeOf);
    // An enum that also takes any other string.
    const isText = (r) => r === 'string' || (types[r.slice(1)]?.enum ?? []).every((v) => typeof v === 'string') && types[r.slice(1)]?.enum;
    if (refs.includes('string') && refs.every(isText)) return 'string';
    return refs.every((r) => r === refs[0]) ? refs[0] : 'any';
  }
  if (t.$ref) {
    if (!t.$ref.startsWith('#/types/')) return 'any';
    const name = decodeURIComponent(t.$ref.slice('#/types/'.length));
    if (!(name in types)) {
      const def = schema.types[name];
      types[name] = null; // types can contain themselves
      types[name] = def.enum ? { enum: def.enum.map((e) => e.value) } : object(def);
    }
    return `#${name}`;
  }
  if (t.type === 'array') return `[]${typeOf(t.items ?? {})}`;
  if (t.type === 'object') return t.additionalProperties ? `{}${typeOf(t.additionalProperties)}` : 'any';
  return t.type ?? 'any';
}

function object(def) {
  const result = { properties: sorted(Object.fromEntries(Object.entries(def.properties ?? {}).map(([k, v]) => [k, typeOf(v)]))) };
  if (def.required?.length) result.required = [...def.required].sort();
  return result;
}

const resources = {};
const functions = {};
for (const token of [...tokens].sort()) {
  const r = schema.resources[token];
  const f = schema.functions[token];
  if (r) resources[token] = { inputs: object({ properties: r.inputProperties, required: r.requiredInputs }), outputs: object({ properties: r.properties }).properties };
  else if (f) functions[token] = { inputs: object(f.inputs ?? {}), outputs: object(f.outputs ?? {}).properties };
  else {
    console.error(`Not in the schema: ${token}`);
    process.exitCode = 1;
  }
}

const lines = (o) => Object.entries(o).map(([k, v]) => `    ${JSON.stringify(k)}: ${JSON.stringify(v)}`).join(',\n');
writeFileSync(
  join(here, 'azure-native.json'),
  `{\n  "version": ${JSON.stringify(schema.version)},\n  "resources": {\n${lines(resources)}\n  },\n  "functions": {\n${lines(functions)}\n  },\n  "types": {\n${lines(sorted(types))}\n  }\n}\n`,
);
console.log(`${Object.keys(resources).length} resources, ${Object.keys(functions).length} functions, ${Object.keys(types).length} types`);
