// JSTS ships no types. Only geometry.ts imports it; everything else sees the typed Shape.
declare module "jsts/*" {
  const value: any;
  export default value;
}
