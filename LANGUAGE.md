# Propane Intermediate Language Specification

The following documents defines the Propane language standard as implemented by the standard Propane toolchain.

:warning: **This document is incomplete, and will continue to undergo changes.**

## Types

Propane is a strongly typed language. Because Propane is designed to be translatable to C, the language shares many similarities to the C standard.

### Base types

The Propane language guarantees the following types exist with the following sizes:

```
byte     signed 8 bit integer
ubyte    unsigned 8 bit integer
short    signed 16 bit integer
ushort   unsigned 16 bit integer
int      signed 32 bit integer
uint     unsigned 32 bit integer
long     signed 64 bit integer
ulong    unsigned 64 bit integer
float    32 bit floating point
double   64 bit floating point
```

Additionally, the alias types `nuint` and `nint` will refer to the native integer types for the current architecture:
* On 32 bit architectures this will be uint and int respectively.
* On 64 bit architectures this will be ulong and long respectively.

Propane implements `void` as an incomplete type. It cannot be declared on a stack or used as a function parameter. However, pointers to void and functions returning void are permitted.

### Pointer types

```c
int*
```

Pointer types behave the same as in C. Pointer arithmetic is automatically scaled by the size of the underlying data type.

The size of a pointer type is dependant on the architecture, but is guaranteed to be the same size as the `nuint` and `nint` types.

### Array types

```c
int[5]
```

Array types are defined to be fixed, static sized collections of a type. Unlike C, arrays in Propane are passed by value, and arithmetic operations performed on a pointer-to-array will scale by the full array size.

### Signature types

```c
void(int,int)*
```

Signature types are implemented as a pointer to a function. Signature types are implemented as an abstract handle to a function that can be dynamically invoked. Unlike C, function pointers cannot be explicitly converted to other types. Signature types can only be assigned with the address of a function which signature exactly matches the parameters and return type, other function pointers of the same type, or a null pointer. Attempting invoke function pointers converted through pointer conversions will result in undefined behaviour.

The size of a function pointer is implementation specific and cannot be guaranteed. Extra care should be taken when using function pointers as fields in structs.

### Structures

```c
struct vector3 pack 4 def
	float x
	float y
	float z
end
```

Like C, Propane includes structures. Structures allow nesting of other types.

Packing can optionally be specified with sizes 1, 2, 4 and 8, and follows layout rules implemented by most mainstream compilers.

## Globals and constants

```c
global
	int global_integer def 15 end
	vector3 global_vec3 def 1.0f 2.0f 3.0f end
end
```

Global are defined as unique data that can be accessed from any function. Globals exist at application startup and have a predetermined value. Globals that do not get initialized with a value default to zero. Uninitialized global data will default to zero.

Constants are similar to globals in scope, but their value must be immutable. Despite being immutable, it is valid to take the address of a constant and use constants in arithmetic expressions. Modifying the value of a constant directly or indirectly through pointer access will result in undefined behaviour. Unlike globals, constants are not guaranteed to exist in memory at a specified location, as compilers might optimize or inline constant values depending on their usage.

Global signature types can be initialized with a function address or a null pointer.

## Functions

```c
function add_numbers returns int param 0: int 1: int end def
	
	stack
		0: int
	end
	
	set {0} (0)
	add {0} (1)
	
	retv {0}
end
```

Functions in Propane are implemented as subroutines that can be invoked from any other function. Propane functions have no support for overloading and each function name has to be unique. Arguments passed to a function are copied by value and functions cannot modify any variables of the calling function's stack, unless passed by pointer.

Functions variable stacks are fixed size and cannot grow or shrink at runtime. Like in C, stack data is not initialized and accessing uninitialized data will result in undefined behaviour.

## Instruction set

### Zero instruction

Noop does nothing.

```
noop
```

### Assignment instructions

`set` and `conv` (convert) provide implicit and explicit conversion between different or equal types (see Conversion rules).

```
set    <address>    <address/constant>    (implicit conversion)
conv   <address>    <address/constant>    (explicit conversion)
```

### Arithmetic instructions

Arithmetic instructions require arithmetic (integral and floating point) types. Right-hand operand must be compatible with destination left-hand operand (see Conversion rules).

```
not    <address>                          (bitwise complement)
neg    <address>                          (negate)
mul    <address>    <address/constant>    (multiply)
div    <address>    <address/constant>    (divide)
mod    <address>    <address/constant>    (modulus)
add    <address>    <address/constant>    (addition)
sub    <address>    <address/constant>    (subtraction)
lsh    <address>    <address/constant>    (left shift)
rsh    <address>    <address/constant>    (right shift)
and    <address>    <address/constant>    (bitwise and)
xor    <address>    <address/constant>    (bitwise exclusive or)
or     <address>    <address/constant>    (bitwise or)
```

### Pointer instructions

Pointer instructions require pointer types as left-hand operand. Left-hand operand cannot be void pointer type.
* `padd` and `psub` will add or substract the operand scaled by the underlying type size. The right-hand operand must be integral.
* `pdif` will take the offset between two pointers, divided by the underlying type size. Both pointers must be of the same type.

```
padd   <address>    <address/constant>    (pointer addition)
psub   <address>    <address/constant>    (pointer substract)
pdif   <address>    <address/constant>    (pointer difference)
```

### Comparison instructions

Comparison instructions require arithmetic or pointer types. All comparison instructions push their result as a return value on the stack as an integer type. Both left-hand and right-hand operands need to be compatible for comparison (see Conversion rules). Void pointer type can only be checked for equality. All comparison instructions push 1 if the expression is true and 0 if false.

```
ceq    <address>    <address/constant>    (compare equal)
cne    <address>    <address/constant>    (compare not equal)
cgt    <address>    <address/constant>    (compare greater than)
cge    <address>    <address/constant>    (compare greater or equal)
clt    <address>    <address/constant>    (compare less than)
cle    <address>    <address/constant>    (compare less or equal)
cze    <address>                          (compare to zero)
cnz    <address>                          (compare not zero)
```

### Control flow instructions

Control flow instructions jump to another instruction within the same function.
* `br` will unconditionally jump to label location.
* All other instructions will jump to label if condition equals to true, where the condition is tested using the comparison instructions defined above.
* The `sw` instruction allows implementation of branch tables, where the first operand is an integral value, and the following operands a list of label locations. The index must be within range of the label list, and is truncated when above 4,294,967,295.

```
br     <label>
beq    <label>      <address>     <address/constant>    (branch if equal)
bne    <label>      <address>     <address/constant>    (branch if not equal)
bgt    <label>      <address>     <address/constant>    (branch if greater than)
bge    <label>      <address>     <address/constant>    (branch if greater or equal)
blt    <label>      <address>     <address/constant>    (branch if less than)
ble    <label>      <address>     <address/constant>    (branch if less or equal)
bze    <label>      <address>                           (branch if zero)
bnz    <label>      <address>                           (branch if not zero)
sw     <address>    <label...>                          (switch)
```

### Call instructions

Call instructions invoke other functions and push the return value on the stack if one is provided.
* `call` will invoke a function using a constant address.
* `callv` (call virtual) will invoke a function using a dynamic signature type variable.
All arguments are copied as parameters on the stack using the same conversion rules as the `set` instruction. The number of arguments must match the number of parameters in the functions signature. Functions that return no value should return using the `ret` instruction, functions that do should return a value with `retv`. Return values are copied onto the caller stack using the same conversion as the `set` instruction.

```
call   <function>     <address/constant...>
callv  <address>    <address/constant...>
ret
retv   <address/constant>
```

### Debug instructions

Dump prints the value of the variable specified at the address to the standard text output.

```
dump   <address/constant>
```

## Conversion rules

### Assignment conversion rules

Assignment conversion rules apply to the `set` and `conv` instructions. The `set` rules also apply to function call arguments and to the value returned by `retv`.

If the left-hand and right-hand operand types are the same, `set` and `conv` both copy the entire value of right to left, regardless of size. This is the only way to assign structs, arrays and signature types.

If the types are not the same, the following conversions are possible:

| Left-hand type | Right-hand type | `set` | `conv` |
|---|---|---|---|
| arithmetic | arithmetic | only if implicit conversion is possible (see Arithmetic conversion rules) | always, regardless of data loss |
| arithmetic | `void*` | no | converts the address to an arithmetic value, regardless of data loss |
| arithmetic | any other pointer type | no | no |
| pointer | integral | no | converts the value to an address, regardless of data loss |
| pointer | floating point | no | no |
| pointer | pointer of another type | no | copies the address, only the underlying type of the pointer changes |

To convert a typed pointer to an arithmetic value, first `conv` it to `void*`. Signature types cannot be converted to or from any other type.

Constants follow slightly different rules:
* An integral constant is accepted as the right-hand operand of any instruction whose left-hand type is integral and can represent its value, even if implicit conversion between the types is not possible. For example, `set` or `add` of the constant `5` to a `byte`, or `cgt` of a `ulong` against the constant `2`.
* `null` can be assigned with `set` to any pointer or signature type.
* An integral constant can be assigned with `set` to a pointer type. It is converted to an address of that value.
* A signature type can only be assigned a function address whose signature exactly matches, a value of the same signature type, or `null`.

All unlisted cases will result in an invalid conversion.

### Arithmetic conversion rules

The arithmetic conversion rules decide when implicit conversion between two different arithmetic types is possible. They apply to `set` and to the right-hand operand of the arithmetic instructions.

The arithmetic conversion rules assume the following order of significance in arithmetic types:

`byte < ubyte < short < ushort < int < uint < long < ulong < float < double`

Implicit conversion is only possible when:
* The left-hand type is `double`. Any arithmetic type converts to it.
* The left-hand type is `float`, and the right-hand type is integral.
* The left-hand type is unsigned, and the right-hand type is unsigned and less significant.
* The left-hand type is signed integral, and the right-hand type is integral (signed or unsigned) and less significant. For example `ubyte` converts to `short` and `uint` converts to `long`, but `uint` does not convert to `int`.

For all of the above cases, the right-hand type is converted to the left-hand type. Conversion of large 64 bit integers to `float` or `double` may lose precision.

The arithmetic instructions add the following rules:
* `lsh` and `rsh` accept any integral right-hand operand, regardless of its size or sign.
* `not`, `and`, `xor` and `or` require integral types.
* `neg` cannot be used on unsigned types.
* `mod` can be used on floating point types.

### Comparison conversion rules

Comparison conversion rules apply to the comparison instructions and the conditional branch instructions.

Pointer types can only be compared to a pointer of the same type. `void*` only allows equality tests: `ceq`, `cne`, `cze` and `cnz` (and `beq`, `bne`, `bze` and `bnz`). Any pointer type can also be compared to `null` with `ceq` and `cne` (or `beq` and `bne`). Signature types can be compared to the same signature type or `null` with `ceq` and `cne`, and tested with `cze` and `cnz`. They cannot be ordered.

If both operand types are arithmetic, the first rule that matches decides the comparison type:
1. If either operand type is `double`, the comparison is performed as `double`.
2. If either operand type is `float`, the comparison is performed as `float`.
3. If both operand types are `int` or less significant, the comparison is performed as `int`.
4. If both operand types are `uint` or less significant, and have the same sign, the comparison is performed as `uint`.
5. If both operand types are `long` or less significant, the comparison is performed as `long`.
6. If both operands have the same sign, the comparison is performed using the most significant type.

Operands of the same type are compared as that type, but types less significant than `int` are compared as `int`. `cze`, `cnz`, `bze` and `bnz` take a single operand.

All unlisted cases will result in an invalid comparison. In practice this means that a `ulong` cannot be compared to any signed type.